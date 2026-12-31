// -----------------------------------------------------------------------------
// ISecureRecordSetupDataverse.cs
//
// T256 (H7b) — the ONE seam between the Secure Record setup procedure and the customer's Dataverse (INCOMING-145
// §2.5; ADR-010: a production Web API implementation + the test fake). Each member is one Dataverse read or one write,
// so the procedure's read-then-write logic — and its "second run writes nothing" property — is tested against an
// in-memory environment, while the Web API shapes are pinned separately (DataverseWebApiSecureRecordSetupTests).
//
// FAULTS: a member throws SecureRecordSetupDataverseException (auth / rate-limited / other) for any HTTP or transport
// fault, and lets the caller's cancellation propagate. "Not found" is data, not a fault, where the step needs to know
// (an absent table's privileges, an absent attribute, a missing deny-list table).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>Which customer environment, and who signs in to it (the BFF app registration — the identity H6/H7 use).</summary>
/// <param name="DataverseUrl">The environment H5 adopted (InterStepState.DataverseEnvUrl) — pinned, never an ambient profile.</param>
/// <param name="TenantId">The run's tenant (§4D I1 — explicit).</param>
/// <param name="ClientId">The BFF app registration (InterStepState.BffAppRegId).</param>
public sealed record SecureRecordSetupTarget(string DataverseUrl, string TenantId, string ClientId);

/// <summary>
/// A business unit. <paramref name="IsDisabled"/> is null when the read did not ask for it or the row carries none: a check
/// that needs an enabled unit accepts false only.
/// </summary>
public sealed record SecureSetupBusinessUnit(Guid Id, string Name, Guid? ParentId, bool? IsDisabled = null);

/// <summary>A team.</summary>
public sealed record SecureSetupTeam(Guid Id, string Name, Guid BusinessUnitId, bool IsDefault);

/// <summary>
/// #2429 (H7c): a team with its <c>teamtype</c> (0 Owner, 1 Access, 2 Security group, 3 Office group; -1 when the row
/// carries none, so it never reads as an Owner team).
/// </summary>
public sealed record SecureSetupTypedTeam(Guid Id, string Name, Guid BusinessUnitId, bool IsDefault, int TeamType);

/// <summary>
/// A security role. <paramref name="ParentRootRoleId"/> ≠ <paramref name="Id"/> means a replica of an ancestor unit's role.
/// <paramref name="RoleTemplateId"/> is the platform role template the role was made from (null for a custom role).
/// </summary>
public sealed record SecureSetupRole(Guid Id, string Name, Guid BusinessUnitId, Guid? ParentRootRoleId, Guid? RoleTemplateId);

/// <summary>#2429 (H7c): a role (the root role or one of its copies) with its <c>isinherited</c> (0 = Team privileges only; null when the row carries none).</summary>
public sealed record SecureSetupRoleInheritance(Guid RoleId, Guid BusinessUnitId, int? IsInherited);

/// <summary>#2429 (H7c): a systemuser holding a role directly, with the business unit it is homed in (null when the row carries none).</summary>
public sealed record SecureSetupRoleHolder(Guid UserId, Guid? HomeBusinessUnitId);

/// <summary>#2429 (H7c): the organization row and its <c>orgdborgsettings</c> XML (null when the row carries none).</summary>
public sealed record SecureSetupOrganizationSettings(Guid OrganizationId, string Name, string? OrgDbOrgSettings);

/// <summary>A privilege from entity metadata.</summary>
public sealed record SecureSetupPrivilege(Guid Id, string Name);

/// <summary>A privilege a role holds, at a depth (<c>Basic</c>, <c>Local</c>, <c>Deep</c>, <c>Global</c>).</summary>
public sealed record SecureSetupHeldPrivilege(Guid PrivilegeId, string? Name, string Depth);

/// <summary>
/// H7b External Collaborators: a privilege with its type and the depths it can be granted at (entity metadata
/// <c>SecurityPrivilegeMetadata</c>, or a <c>privilege</c> row). <paramref name="PrivilegeType"/> is empty for a privilege
/// read by name.
/// </summary>
public sealed record SecureSetupPrivilegeDefinition(
    Guid Id, string Name, string PrivilegeType, bool CanBeBasic, bool CanBeLocal, bool CanBeDeep, bool CanBeGlobal);

/// <summary>H7b External Collaborators: a table's ownership (<c>UserOwned</c>, <c>OrganizationOwned</c>, …) and every privilege on it.</summary>
public sealed record SecureSetupTableMetadata(string LogicalName, string OwnershipType, IReadOnlyList<SecureSetupPrivilegeDefinition> Privileges);

/// <summary>A user member of a field-security profile.</summary>
public sealed record SecureSetupProfileUser(Guid UserId, Guid? ApplicationId);

/// <summary>A systemuser holding a role directly; <paramref name="ApplicationId"/> is null for an interactive (non-application) user.</summary>
public sealed record SecureSetupRoleUser(Guid UserId, Guid? ApplicationId);

/// <summary>One field permission on a column: which profile, which table, and its Read/Create/Update grants (4 = allowed).</summary>
public sealed record SecureSetupFieldPermission(Guid ProfileId, string EntityName, int CanRead, int CanCreate, int CanUpdate);

/// <summary>S32: one field permission a profile holds, with its column and its "read unmasked" grant (0 = not allowed).</summary>
public sealed record SecureSetupProfileFieldPermission(
    string EntityName, string AttributeName, int CanRead, int CanCreate, int CanUpdate, int CanReadUnmasked);

/// <summary>A column's attribute-metadata exposure settings (S22): is it audited, and is it valid for Advanced Find.</summary>
public sealed record SecureSetupAttributeExposure(bool IsAuditEnabled, bool IsValidForAdvancedFind);

/// <summary>A table's Web API entity set and primary key.</summary>
public sealed record SecureSetupTableIdentity(string LogicalName, string EntitySetName, string PrimaryIdAttribute);

/// <summary>The <c>sprk_noaccessentry</c> probe: present, or missing with the environment's answer.</summary>
public sealed record SecureSetupNoAccessEntryProbe(bool Present, string Detail);

/// <summary>Why a Dataverse call failed.</summary>
public enum SecureRecordSetupFaultKind
{
    /// <summary>Token acquisition failed, or 401/403.</summary>
    Auth = 1,

    /// <summary>429.</summary>
    RateLimited = 2,

    /// <summary>Any other status, a transport fault, a timeout or an unreadable body.</summary>
    Other = 3,
}

/// <summary>A Dataverse call failed. The handler maps <see cref="Kind"/> to a Resumable rejection code.</summary>
public sealed class SecureRecordSetupDataverseException : Exception
{
    /// <summary>Creates the exception.</summary>
    public SecureRecordSetupDataverseException(SecureRecordSetupFaultKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    /// <summary>The fault class.</summary>
    public SecureRecordSetupFaultKind Kind { get; }

    /// <summary>
    /// What a resume will meet, when it is not "every step reads first, so resuming is safe" (S31: a team or role this run
    /// created and did not finish is refused by the next run until an administrator repairs it). Null = the default advice.
    /// </summary>
    public string? ResumeAdvice { get; init; }
}

/// <summary>Dataverse reads and writes the Secure Record setup needs — one member per call.</summary>
public interface ISecureRecordSetupDataverse
{
    // ---------------- reads ----------------

    /// <summary>Probes <c>sprk_noaccessentries</c> with the BFF deny-list reader's own <c>$select</c>.</summary>
    Task<SecureSetupNoAccessEntryProbe> ProbeNoAccessEntryAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>S0: <c>organization.sharetopreviousowneronassign</c>.</summary>
    Task<bool> ReadShareToPreviousOwnerOnAssignAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>The business units with no parent (expected: exactly one).</summary>
    Task<IReadOnlyList<SecureSetupBusinessUnit>> FindRootBusinessUnitsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>S1: the business units with this name (at most two returned — enough to see ambiguity).</summary>
    Task<IReadOnlyList<SecureSetupBusinessUnit>> FindBusinessUnitsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>T259 (§6 T1): the business unit with this id, or null when there is none.</summary>
    Task<SecureSetupBusinessUnit?> GetBusinessUnitAsync(SecureRecordSetupTarget target, Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>T259 (§6 T3): the business unit of a systemuser, or null when the user does not exist.</summary>
    Task<Guid?> GetUserBusinessUnitAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>S2: up to <paramref name="top"/> systemusers of the unit — enabled or disabled, human or application.</summary>
    Task<IReadOnlyList<Guid>> ListBusinessUnitUsersAsync(SecureRecordSetupTarget target, Guid businessUnitId, int top, CancellationToken cancellationToken);

    /// <summary>S3: the unit's NAMED, non-default OWNER teams with this name (at most two returned).</summary>
    Task<IReadOnlyList<SecureSetupTeam>> FindNamedOwnerTeamsAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, CancellationToken cancellationToken);

    /// <summary>Default teams — of one unit, or of every unit when <paramref name="businessUnitId"/> is null (S11).</summary>
    Task<IReadOnlyList<SecureSetupTeam>> FindDefaultTeamsAsync(SecureRecordSetupTarget target, Guid? businessUnitId, CancellationToken cancellationToken);

    /// <summary>S3/S9: up to <paramref name="top"/> members of the team, of any principal kind.</summary>
    Task<IReadOnlyList<Guid>> ListTeamMembersAsync(SecureRecordSetupTarget target, Guid teamId, int top, CancellationToken cancellationToken);

    /// <summary>S4: the roles of this name in the unit (at most two returned).</summary>
    Task<IReadOnlyList<SecureSetupRole>> FindRolesAsync(SecureRecordSetupTarget target, string name, Guid businessUnitId, CancellationToken cancellationToken);

    /// <summary>S23: every copy of the role of this name, in every business unit (Dataverse copies a root role into each unit).</summary>
    Task<IReadOnlyList<SecureSetupRole>> FindRoleCopiesAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>S23: the systemusers holding the role directly, with their application id (null = interactive).</summary>
    Task<IReadOnlyList<SecureSetupRoleUser>> ListRoleUsersAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S23: the roles a systemuser holds directly.</summary>
    Task<IReadOnlyList<SecureSetupRole>> ListUserRolesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>S24: the teams a systemuser is a member of, its business unit's default team included (it inherits their roles).</summary>
    Task<IReadOnlyList<SecureSetupTeam>> ListUserTeamsAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>S24: the field-security profiles a systemuser is a direct member of.</summary>
    Task<IReadOnlyList<Guid>> ListUserProfilesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>
    /// S24 (task 267): the field-security profiles a team is a member of — the per-TEAM answer
    /// (<see cref="ListProfileTeamsAsync"/> answers per profile). The ontology writer unit's default team must be in none.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListTeamProfilesAsync(SecureRecordSetupTarget target, Guid teamId, CancellationToken cancellationToken);

    /// <summary>S7/S8/T4: the roles a team holds.</summary>
    Task<IReadOnlyList<SecureSetupRole>> ListTeamRolesAsync(SecureRecordSetupTarget target, Guid teamId, CancellationToken cancellationToken);

    /// <summary>S9: the teams holding the role.</summary>
    Task<IReadOnlyList<Guid>> ListRoleTeamHoldersAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S9: the users holding the role directly.</summary>
    Task<IReadOnlyList<Guid>> ListRoleUserHoldersAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S5: the table's Read privileges from entity metadata (empty when the table does not exist).</summary>
    Task<IReadOnlyList<SecureSetupPrivilege>> GetReadPrivilegesAsync(SecureRecordSetupTarget target, string logicalName, CancellationToken cancellationToken);

    /// <summary>S5/S6/S9/T4: what the role holds (<c>RetrieveRolePrivilegesRole</c>).</summary>
    Task<IReadOnlyList<SecureSetupHeldPrivilege>> GetRolePrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S10/S14: field-security profiles with this name (at most two returned).</summary>
    Task<IReadOnlyList<Guid>> FindFieldSecurityProfilesAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>S11/S12: the teams associated with a profile.</summary>
    Task<IReadOnlyList<Guid>> ListProfileTeamsAsync(SecureRecordSetupTarget target, Guid profileId, CancellationToken cancellationToken);

    /// <summary>S12: the users associated with a profile.</summary>
    Task<IReadOnlyList<SecureSetupProfileUser>> ListProfileUsersAsync(SecureRecordSetupTarget target, Guid profileId, CancellationToken cancellationToken);

    /// <summary>S13/S14: every field permission on the column, in every table and profile.</summary>
    Task<IReadOnlyList<SecureSetupFieldPermission>> ListFieldPermissionsAsync(SecureRecordSetupTarget target, string attributeLogicalName, CancellationToken cancellationToken);

    /// <summary>S32: every field permission the profile holds, on every table and column. A row without a grant value throws.</summary>
    Task<IReadOnlyList<SecureSetupProfileFieldPermission>> ListProfileFieldPermissionsAsync(SecureRecordSetupTarget target, Guid profileId, CancellationToken cancellationToken);

    /// <summary>S32: the systemusers with this application id, enabled or disabled (at most two returned).</summary>
    Task<IReadOnlyList<Guid>> FindApplicationUsersAsync(SecureRecordSetupTarget target, Guid applicationId, CancellationToken cancellationToken);

    /// <summary>S14: the column's <c>IsSecured</c>, or null when the table or column does not exist.</summary>
    Task<bool?> IsAttributeSecuredAsync(SecureRecordSetupTarget target, string tableLogicalName, string attributeLogicalName, CancellationToken cancellationToken);

    /// <summary>
    /// S22 (ISS-025 / #1803): the column's audit and Advanced Find settings (the <c>Value</c> of each managed property), or null
    /// when the table or column does not exist. A response that carries neither value throws (never read as "off").
    /// </summary>
    Task<SecureSetupAttributeExposure?> GetAttributeExposureAsync(SecureRecordSetupTarget target, string tableLogicalName, string attributeLogicalName, CancellationToken cancellationToken);

    /// <summary>S13: the table's entity set and primary key.</summary>
    Task<SecureSetupTableIdentity> GetTableIdentityAsync(SecureRecordSetupTarget target, string tableLogicalName, CancellationToken cancellationToken);

    /// <summary>S13: up to <paramref name="top"/> rows whose column is NULL.</summary>
    Task<IReadOnlyList<Guid>> ListRowsWithNullColumnAsync(SecureRecordSetupTarget target, SecureSetupTableIdentity table, string attributeLogicalName, int top, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): every team with this name, in every unit and of every type (default teams included), every page.</summary>
    Task<IReadOnlyList<SecureSetupTypedTeam>> FindTeamsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): every business unit (the script reads the whole tree once), every page.</summary>
    Task<IReadOnlyList<SecureSetupBusinessUnit>> ListBusinessUnitsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): every business unit Dataverse's own <c>name eq</c> filter matches (case- and accent-insensitive), every page.</summary>
    Task<IReadOnlyList<SecureSetupBusinessUnit>> FindAllBusinessUnitsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): the teams holding the role, each with the business unit it is in, every page.</summary>
    Task<IReadOnlyList<SecureSetupTeam>> ListRoleTeamsAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>
    /// #2429 (H7c): the root role <paramref name="rootRoleId"/> and every copy of it (<c>_parentrootroleid_value</c>), each with
    /// its business unit and <c>isinherited</c>, every page.
    /// </summary>
    Task<IReadOnlyList<SecureSetupRoleInheritance>> ListRoleInheritanceAsync(SecureRecordSetupTarget target, Guid rootRoleId, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): the users holding the role directly, each with the business unit it is homed in, every page.</summary>
    Task<IReadOnlyList<SecureSetupRoleHolder>> ListRoleUserHomesAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): the names of every privilege a systemuser holds through its roles and teams (<c>RetrieveUserPrivileges</c>).</summary>
    Task<IReadOnlyList<string>> GetUserPrivilegeNamesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): the organization row's id, name and <c>orgdborgsettings</c> (exactly one row, or a fault).</summary>
    Task<SecureSetupOrganizationSettings> ReadOrganizationSettingsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>
    /// #2429 (H7c): every role whose parent root role is <paramref name="rootRoleId"/> — the copies Dataverse makes of a
    /// root role in every child unit (the root role itself included when Dataverse reports it as its own root), every page.
    /// </summary>
    Task<IReadOnlyList<SecureSetupRole>> ListRoleCopiesAsync(SecureRecordSetupTarget target, Guid rootRoleId, CancellationToken cancellationToken);

    /// <summary>
    /// H7b External Collaborators: the table's ownership type and every privilege on it, from entity metadata; null when the
    /// table does not exist.
    /// </summary>
    Task<SecureSetupTableMetadata?> GetTableMetadataAsync(SecureRecordSetupTarget target, string logicalName, CancellationToken cancellationToken);

    /// <summary>
    /// H7b External Collaborators: the <c>privilege</c> rows with these exact names (every page); a name with no row is
    /// simply absent from the result.
    /// </summary>
    Task<IReadOnlyList<SecureSetupPrivilegeDefinition>> FindPrivilegesByNameAsync(SecureRecordSetupTarget target, IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    // ---------------- writes ----------------

    /// <summary>S1: creates a business unit under <paramref name="parentId"/>; returns its id.</summary>
    Task<Guid> CreateBusinessUnitAsync(SecureRecordSetupTarget target, string name, Guid parentId, CancellationToken cancellationToken);

    /// <summary>S3: creates an OWNER team (teamtype 0) in the unit; returns its id.</summary>
    Task<Guid> CreateOwnerTeamAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, string description, CancellationToken cancellationToken);

    /// <summary>S4: creates a role IN the unit (setup guide §5.2); returns its id.</summary>
    Task<Guid> CreateRoleAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, string description, CancellationToken cancellationToken);

    /// <summary>
    /// #2429 (H7c): creates a role IN the unit with <c>isinherited</c> set on the create (the directly assigned role is created
    /// with 0, Team privileges only); returns its id.
    /// </summary>
    Task<Guid> CreateRoleWithIsInheritedAsync(SecureRecordSetupTarget target, Guid businessUnitId, string name, string description, int isInherited, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): sets the role's <c>isinherited</c> (<c>If-Match: *</c>, never an upsert). Copies follow the root role.</summary>
    Task SetRoleIsInheritedAsync(SecureRecordSetupTarget target, Guid roleId, int isInherited, CancellationToken cancellationToken);

    /// <summary>#2429 (H7c): <c>AddPrivilegesRole</c> at <paramref name="depth"/> (<c>Basic</c>, <c>Local</c>, <c>Deep</c>).</summary>
    Task AddPrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, Guid businessUnitId, IReadOnlyList<SecureSetupPrivilege> privileges, string depth, CancellationToken cancellationToken);

    /// <summary>
    /// #2429 (H7c): an ORG-WIDE write, <c>PATCH organizations(id)</c> with <c>orgdborgsettings</c> (<c>If-Match: *</c>). The
    /// caller builds the document from a read made immediately before and checks a read-back.
    /// </summary>
    Task WriteOrgDbOrgSettingsAsync(SecureRecordSetupTarget target, Guid organizationId, string orgDbOrgSettings, CancellationToken cancellationToken);

    /// <summary>S5: <c>AddPrivilegesRole</c> at <c>Basic</c> depth.</summary>
    Task AddBasicPrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, Guid businessUnitId, IReadOnlyList<SecureSetupPrivilege> privileges, CancellationToken cancellationToken);

    /// <summary>S6: <c>RemovePrivilegeRole</c> (parameter: the entity reference <c>Privilege</c>).</summary>
    Task RemovePrivilegeAsync(SecureRecordSetupTarget target, Guid roleId, Guid privilegeId, CancellationToken cancellationToken);

    /// <summary>S7: gives the team the role.</summary>
    Task AssociateTeamRoleAsync(SecureRecordSetupTarget target, Guid teamId, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S23: gives the systemuser the role (the copy in the user's own business unit).</summary>
    Task AssociateUserRoleAsync(SecureRecordSetupTarget target, Guid systemUserId, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S8: takes the role from the team.</summary>
    Task DisassociateTeamRoleAsync(SecureRecordSetupTarget target, Guid teamId, Guid roleId, CancellationToken cancellationToken);

    /// <summary>S11: adds a team to a field-security profile.</summary>
    Task AssociateProfileTeamAsync(SecureRecordSetupTarget target, Guid profileId, Guid teamId, CancellationToken cancellationToken);

    /// <summary>S12: adds a user to a field-security profile.</summary>
    Task AssociateProfileUserAsync(SecureRecordSetupTarget target, Guid profileId, Guid userId, CancellationToken cancellationToken);

    /// <summary>S13: sets the row's column to false (<c>If-Match: *</c> — never an upsert).</summary>
    Task SetColumnFalseAsync(SecureRecordSetupTarget target, SecureSetupTableIdentity table, Guid rowId, string attributeLogicalName, CancellationToken cancellationToken);

    /// <summary>
    /// #2429 (H7c): <c>RemoveMembersTeam</c>. Called only on a team the same run created (a member it has then was added by
    /// the create itself, never by a person — scripts/Set-CustomerOwnerTeams.ps1).
    /// </summary>
    Task RemoveTeamMembersAsync(SecureRecordSetupTarget target, Guid teamId, IReadOnlyList<Guid> userIds, CancellationToken cancellationToken);
}
