// -----------------------------------------------------------------------------
// CustomerOwnerTeamsRejectionCodes.cs
//
// #2429 (H7c) — the rejection codes of the customer owner teams handler, one per refusal of
// scripts/Set-CustomerOwnerTeams.ps1 (the reference implementation, unified-access-control-r2 task 194b). The
// infrastructure codes are the shared ones H7/H7b use (EnvVarValuesRejectionCodes) — one code for one condition across the
// Dataverse handlers.
//
// §4C CLASS: QuarantineRequired where the script says the answer is an owner decision — a customer unit that is missing,
// is the root, is the Secure Record unit or is not a direct child of the root (H10 recorded it; something changed it since);
// two teams of a declared name in the customer unit ("resolve it by hand (owner decision)"); and the drift -Apply refuses
// (OWNER DECISION NEEDED: a member, another role on the team, the wrong team type, a default team, a role assigned
// elsewhere). The handler never removes a member it did not add, moves a team, or takes a role off anyone. Every other
// failure is Resumable: every write is guarded by a read, so a resume picks up where the run stopped. #2429 adds the
// script's refusals for the ontology writer's unit, the Direct-message unit, the tree's shape, the directly assigned role
// and the org setting (each class on its constant). The Direct message setup reuses the team and role codes above and adds
// the unit's own.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.EnvVarValues;

namespace Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;

/// <summary>Rejection codes returned by <see cref="H7cCustomerOwnerTeamsHandler"/>.</summary>
public static class CustomerOwnerTeamsRejectionCodes
{
    /// <summary>The environment does not report exactly one root business unit (Resumable).</summary>
    public const string RootBusinessUnitUnresolved = "owner_teams.root_bu_unresolved";

    /// <summary>
    /// No business unit, or more than one, carries the Secure Record unit's name (config/secure-record-owner-role.json). H7b
    /// creates it before H7c, so a name that matches nothing would let the Secure Record unit pass as a customer unit
    /// (the script's R4b-4 fail-closed rule) (Resumable).
    /// </summary>
    public const string SecureBusinessUnitUnresolved = "owner_teams.secure_bu_unresolved";

    /// <summary>The customer's business unit H10 recorded does not exist (QuarantineRequired).</summary>
    public const string CustomerBusinessUnitMissing = "owner_teams.customer_bu_missing";

    /// <summary>The customer's business unit is the ROOT unit, which holds only Spaarke product data (QuarantineRequired).</summary>
    public const string CustomerBusinessUnitIsRoot = "owner_teams.customer_bu_is_root";

    /// <summary>The customer's business unit is the Secure Record unit, never a customer unit (QuarantineRequired).</summary>
    public const string CustomerBusinessUnitIsSecure = "owner_teams.customer_bu_is_secure";

    /// <summary>
    /// The customer's business unit is not a DIRECT child of the root: the teams live in the customer's TOP unit, which the
    /// BFF walks up to from any unit below (QuarantineRequired).
    /// </summary>
    public const string CustomerBusinessUnitWrongParent = "owner_teams.customer_bu_wrong_parent";

    /// <summary>Metadata names a table's Read privilege differently from the file, or reports none or several (Resumable).</summary>
    public const string PrivilegeNameMismatch = "owner_teams.privilege_name_mismatch";

    /// <summary>More than one team of a declared name is in the customer unit — resolved by hand (QuarantineRequired).</summary>
    public const string TeamAmbiguous = "owner_teams.team_ambiguous";

    /// <summary>More than one role of a declared name is in the root unit (Resumable).</summary>
    public const string RoleAmbiguous = "owner_teams.role_ambiguous";

    /// <summary>OWNER DECISION: a declared team has a member — it must have none, ever (QuarantineRequired).</summary>
    public const string TeamHasMembers = "owner_teams.team_has_members";

    /// <summary>OWNER DECISION: a declared team is not an Owner team (teamtype 0), or is a unit's default team (QuarantineRequired).</summary>
    public const string TeamNotOwnerTeam = "owner_teams.team_not_owner_team";

    /// <summary>OWNER DECISION: a declared team holds a role other than its own role's copy (QuarantineRequired).</summary>
    public const string TeamHasOtherRole = "owner_teams.team_has_other_role";

    /// <summary>
    /// OWNER DECISION: a declared role (or a copy of it) is assigned to a user, or to a team other than a team of its name
    /// in a customer top unit holding that unit's copy (QuarantineRequired).
    /// </summary>
    public const string RoleAssignedElsewhere = "owner_teams.role_assigned_elsewhere";

    /// <summary>A declared role has no copy in the customer unit to assign after it was created or read (Resumable).</summary>
    public const string RoleCopyMissing = "owner_teams.role_copy_missing";

    /// <summary>The re-read end state still shows drift (Resumable).</summary>
    public const string VerifyFailed = "owner_teams.verify_failed";

    /// <summary>The embedded declared role files are missing or invalid — a build defect (Resumable after a fixed Worker deploy).</summary>
    public const string RoleSetInvalid = "owner_teams.role_set_invalid";

    // ---- #2429: the ontology writer's unit, the Direct-message unit and the tree's shape (the script's refusals) ----

    /// <summary>More than one business unit carries the ontology writer's unit name; which one is the writer's is not guessable (Resumable).</summary>
    public const string WriterBusinessUnitAmbiguous = "owner_teams.writer_bu_ambiguous";

    /// <summary>
    /// The ontology writer's unit H10 recorded is not the unit of that name, or no longer exists (QuarantineRequired: H10
    /// created it; something changed it since).
    /// </summary>
    public const string WriterBusinessUnitMismatch = "owner_teams.writer_bu_mismatch";

    /// <summary>The Secure Record unit's name names the ontology writer's unit — a misconfigured name (QuarantineRequired).</summary>
    public const string SecureBusinessUnitIsWriterUnit = "owner_teams.secure_bu_is_writer_unit";

    /// <summary>The customer's business unit is the ontology writer's unit, never a customer unit (QuarantineRequired).</summary>
    public const string CustomerBusinessUnitIsWriterUnit = "owner_teams.customer_bu_is_writer_unit";

    /// <summary>
    /// The customer's business unit is the Direct-message unit — by its name, or because it holds a team with the
    /// Direct-message owner role (found by role id) — never a customer unit (QuarantineRequired).
    /// </summary>
    public const string CustomerBusinessUnitIsDirectUnit = "owner_teams.customer_bu_is_direct_unit";

    /// <summary>
    /// The root, Secure Record or the ontology writer's unit sits inside the customer's subtree: the tree is not the shape
    /// the isolation rests on (D-123) (QuarantineRequired).
    /// </summary>
    public const string TopologyMisplaced = "owner_teams.topology_misplaced";

    /// <summary>OWNER DECISION: a team of a declared name sits in the root, Secure Record or the ontology writer's unit, or below either (QuarantineRequired).</summary>
    public const string TeamMisplaced = "owner_teams.team_misplaced";

    // ---- #2429 (089d option R): the directly assigned role (Billing Rule Reader) ----

    /// <summary>OWNER DECISION: a team holds a copy of the directly assigned role; no team may hold it (QuarantineRequired).</summary>
    public const string RoleHeldByTeam = "owner_teams.role_held_by_team";

    /// <summary>OWNER DECISION: a holder of the customer unit's copy does not hold the declared holder privilege (QuarantineRequired).</summary>
    public const string HolderPrivilegeMissing = "owner_teams.holder_privilege_missing";

    /// <summary>
    /// OWNER DECISION: a holder of the directly assigned role is homed outside the unit whose copy it holds (or the units
    /// below it) (QuarantineRequired).
    /// </summary>
    public const string HolderUnitOutside = "owner_teams.holder_unit_outside";

    // ---- #2429 (089d option R): the org setting EnableOwnershipAcrossBusinessUnits ----

    /// <summary>organization.orgdborgsettings does not parse as XML, or is not an &lt;OrgSettings&gt; document; nothing is written (QuarantineRequired).</summary>
    public const string OrgSettingUnreadable = "owner_teams.org_setting_unreadable";

    /// <summary>
    /// orgdborgsettings changed between the run's first read and the read immediately before the write (someone else
    /// wrote it); nothing was written (Resumable: the next run plans from the current value).
    /// </summary>
    public const string OrgSettingChangedDuringRun = "owner_teams.org_setting_changed_during_run";

    /// <summary>The org setting does not read back as true after the write (Resumable).</summary>
    public const string OrgSettingNotApplied = "owner_teams.org_setting_not_applied";

    /// <summary>
    /// orgdborgsettings changed beyond the one element after the write (other than the two companion elements Dataverse adds
    /// with it, ISS-053) — an owner must look at it (QuarantineRequired).
    /// </summary>
    public const string OrgSettingChangedBeyond = "owner_teams.org_setting_changed_beyond";

    // ---- The Direct message setup (one unit, team and role per environment; refused, never repaired) ----

    /// <summary>
    /// More than one business unit carries the Direct-message unit's name, or the read-back after the create finds a second
    /// one (two runs at once) (Resumable).
    /// </summary>
    public const string DirectBusinessUnitAmbiguous = "owner_teams.direct_bu_ambiguous";

    /// <summary>
    /// The unit of the Direct-message unit's name is the root, the Secure Record unit, the ontology writer's unit or the
    /// External Collaborators unit (QuarantineRequired).
    /// </summary>
    public const string DirectBusinessUnitIsReserved = "owner_teams.direct_bu_is_reserved";

    /// <summary>The Direct-message unit is not a DIRECT child of the root (QuarantineRequired).</summary>
    public const string DirectBusinessUnitWrongParent = "owner_teams.direct_bu_wrong_parent";

    /// <summary>The Direct-message unit is disabled, or Dataverse does not say that it is enabled (QuarantineRequired).</summary>
    public const string DirectBusinessUnitDisabled = "owner_teams.direct_bu_disabled";

    /// <summary>OWNER DECISION: a user is homed in the Direct-message unit; it must have none (QuarantineRequired).</summary>
    public const string DirectBusinessUnitHasUsers = "owner_teams.direct_bu_has_users";

    /// <summary>The default team of the Direct-message unit holds a role, in a unit this run did not create; it must hold none (QuarantineRequired).</summary>
    public const string DirectBusinessUnitTeamHoldsRole = "owner_teams.direct_bu_team_holds_role";

    /// <summary>
    /// A Direct-message owner role this run did not create holds more, or less, than config/direct-message-owner-role.json
    /// declares, or a declared privilege at another depth. It is never adjusted (QuarantineRequired).
    /// </summary>
    public const string DirectRolePrivilegesDiffer = "owner_teams.direct_role_privileges_differ";

    /// <summary>
    /// The Secure Record unit does not hold exactly one owner team of the Secure Record owner team's name; exactly one is
    /// required. H7b creates that team (Resumable).
    /// </summary>
    public const string SecureOwnerTeamUnresolved = "owner_teams.secure_owner_team_unresolved";

    // ---- Shared with H7 / H7b (EnvVarValuesRejectionCodes) ----

    /// <summary>The run row is not in the customer's partition.</summary>
    public const string RunNotFound = EnvVarValuesRejectionCodes.RunNotFound;

    /// <summary>A required upstream value (intake or another handler's output) is absent.</summary>
    public const string MissingUpstreamState = EnvVarValuesRejectionCodes.MissingUpstreamState;

    /// <summary>The FR-39 chain needs the BFF app-registration secret and none is configured.</summary>
    public const string MissingClientSecret = EnvVarValuesRejectionCodes.MissingClientSecret;

    /// <summary>Token acquisition failed, or Dataverse answered 401/403.</summary>
    public const string DataverseAuthFailure = EnvVarValuesRejectionCodes.DataverseAuthFailure;

    /// <summary>Dataverse answered 429.</summary>
    public const string RateLimited = EnvVarValuesRejectionCodes.RateLimited;

    /// <summary>Any other Dataverse or transport fault — a read that fails is a failure, never "absent".</summary>
    public const string DataverseInvocationFailed = EnvVarValuesRejectionCodes.WriterInvocationFailed;

    /// <summary>A concurrent writer advanced the run between H7c's read and its state write.</summary>
    public const string ConcurrentWriteConflict = EnvVarValuesRejectionCodes.ConcurrentWriteConflict;

    /// <summary>The run row was deleted while H7c was in flight.</summary>
    public const string RunDeletedDuringWrite = EnvVarValuesRejectionCodes.RunDeletedDuringWrite;
}
