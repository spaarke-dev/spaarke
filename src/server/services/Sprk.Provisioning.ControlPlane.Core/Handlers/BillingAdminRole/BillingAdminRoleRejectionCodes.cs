// -----------------------------------------------------------------------------
// BillingAdminRoleRejectionCodes.cs
//
// P3 (H11c) — rejection codes and gate ids of the Billing Administrator role step. Each failure is recorded as the failure
// marker "h11c-{code}" (cleared when H11c later succeeds). The two manual gates are real gates whose verifier is H11c, so
// POST /api/runs/{id}/gates/{gateId}/advance re-runs the step once a person has acted; H11c re-checks and passes only when
// the condition holds (the advance itself approves nothing).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;

/// <summary>H11c rejection codes (§4C: Resumable — every write is read-compare-write, a re-run writes only what is still owed).</summary>
public static class BillingAdminRoleRejectionCodes
{
    /// <summary>The run row was not found.</summary>
    public const string RunNotFound = "billing-admin-run-not-found";

    /// <summary>A required upstream value (tenantId, subscriptionId, DataverseEnvUrl, BffAppRegId, the BFF's names) is absent.</summary>
    public const string MissingUpstreamState = "billing-admin-missing-upstream-state";

    /// <summary>The run's tenancy model is neither Model1 nor Model2.</summary>
    public const string InvalidTenancyModel = "billing-admin-invalid-tenancy-model";

    /// <summary>The embedded grants file or required-ancestors file is missing or invalid.</summary>
    public const string GrantsFileInvalid = "billing-admin-grants-file-invalid";

    /// <summary>A table or privilege of the grants file is missing, misnamed or not grantable at its depth (step 0).</summary>
    public const string MetadataMismatch = "billing-admin-metadata-mismatch";

    /// <summary>The environment does not have exactly one root business unit.</summary>
    public const string RootBusinessUnit = "billing-admin-root-business-unit";

    /// <summary>A named role (Core User, Basic User) is not a single root role in the root business unit.</summary>
    public const string RoleNotSingleRoot = "billing-admin-role-not-single-root";

    /// <summary>The Billing Administrator role (the fixed id of the role source) does not exist.</summary>
    public const string RoleMissing = "billing-admin-role-missing";

    /// <summary>The role's id, name or business unit does not match the role source.</summary>
    public const string RoleMismatch = "billing-admin-role-mismatch";

    /// <summary>Check 1: the External Collaborators unit or its default team is not set up (H7b's step).</summary>
    public const string ExternalCollaboratorsUnit = "billing-admin-external-collaborators-unit";

    /// <summary>Check 1: the External Collaborators default team holds a granted role or a covered privilege.</summary>
    public const string ExternalCollaboratorsTeamRole = "billing-admin-external-collaborators-team-role";

    /// <summary>Check 2: an Entra group team holds a granted role or a covered privilege.</summary>
    public const string GroupTeamHoldsGrantedRole = "billing-admin-group-team-holds-granted-role";

    /// <summary>Check 3: a role a flagged-external user holds is a granted role or holds a covered privilege.</summary>
    public const string FlaggedUserPlacement = "billing-admin-flagged-user-placement";

    /// <summary>Check 3: the flagged-external users or their roles could not be read (never "no problem").</summary>
    public const string FlaggedUserReadFailed = "billing-admin-flagged-user-read-failed";

    /// <summary>Check 4: the stamp BFF's settings could not be read.</summary>
    public const string SettingsReadFailed = "billing-admin-settings-read-failed";

    /// <summary>Core User holds a privilege on the Procedure tables or the Stored File beyond the O-6 Reads.</summary>
    public const string CoreUserForbiddenPrivilege = "billing-admin-core-user-forbidden-privilege";

    /// <summary>The Billing Administrator holds a privilege the grants file forbids (step 3 removes nothing).</summary>
    public const string BillingRoleForbiddenPrivilege = "billing-admin-role-forbidden-privilege";

    /// <summary>The Billing Administrator holds a privilege outside its set and the platform defaults (the script's -Verify gap).</summary>
    public const string BillingRoleExtraPrivilege = "billing-admin-role-extra-privilege";

    /// <summary>The Billing Administrator holds a wanted privilege deeper than wanted (never lowered, except the one Read).</summary>
    public const string BillingRoleOverGrant = "billing-admin-role-over-grant";

    /// <summary>A strip role holds something on sprk_ruleset beyond the Read at the source depth.</summary>
    public const string RulesetUnexpectedPrivilege = "billing-admin-ruleset-unexpected-privilege";

    /// <summary>A write did not read back as planned, or the role changed beyond it.</summary>
    public const string ReadbackMismatch = "billing-admin-readback-mismatch";

    /// <summary>A business-unit copy of a changed role does not hold the planned state after the wait.</summary>
    public const string CopyDivergence = "billing-admin-copy-divergence";

    /// <summary>A team holds the Billing Administrator role (root or copy): it is assigned to users only (uac-r2 K-1).</summary>
    public const string TeamHolder = "billing-admin-team-holder";

    /// <summary>Step 6: a Spaarke role other than the Billing Administrator holds a privilege on sprk_ruleset (D-185).</summary>
    public const string VerifyFailed = "billing-admin-verify-failed";

    /// <summary>A Dataverse read failed.</summary>
    public const string DataverseReadFailed = "billing-admin-dataverse-read-failed";

    /// <summary>A Dataverse write failed.</summary>
    public const string DataverseWriteFailed = "billing-admin-dataverse-write-failed";

    /// <summary>A collaborator threw (an infrastructure error); nothing after it ran.</summary>
    public const string InfrastructureError = "billing-admin-infrastructure-error";

    /// <summary>Another writer advanced the run between H11c's read and write.</summary>
    public const string ConcurrentWriteConflict = "billing-admin-concurrent-write-conflict";

    /// <summary>The run row was deleted while H11c was in flight.</summary>
    public const string RunDeletedDuringWrite = "billing-admin-run-deleted-during-write";
}

/// <summary>H11c gate ids and remedies.</summary>
public static class BillingAdminRoleGates
{
    /// <summary>Verified when H11c completes (with the run's evidence) — or skips.</summary>
    public const string BillingAdminRole = "h11c-billing-admin-role";

    /// <summary>
    /// Manual: the deployed BFF build is not proven to contain #3786, the flagged-user placement job (uac-r2 ruling 5) — the
    /// required-ancestors map, its entry, the build commit or isAncestor = true is missing, or the entry's sha is not the one
    /// config/bff-required-ancestors.json names.
    /// </summary>
    public const string BffPlacementJobAncestry = "h11c-bff-placement-job-ancestry";

    /// <summary>
    /// Remedy for <see cref="BffPlacementJobAncestry"/>. Not "re-run H9, then advance": nothing re-runs a completed H9 inside
    /// a run, and advancing this gate re-reads the same map, so it gates again. The map comes only from a new run's H9.
    /// </summary>
    public const string BffPlacementJobAncestryRemedy =
        "Cancel this run. Publish the BFF artifact (publish-bff-artifact.yml, publish: true) from a master commit that " +
        "contains #3786 (e92d589816), then start a new (upgrade) run for this customer: its H9 deploys that build and " +
        "records the manifest's requiredAncestors map, which this step then checks. Advancing this gate in this run " +
        "re-reads the unchanged map and stops here again.";

    /// <summary>Manual: the stamp BFF's flagged-user placement writes are not on (production slot).</summary>
    public const string PlacementSwitchOff = "h11c-placement-switch-off";

    /// <summary>Remedy for <see cref="PlacementSwitchOff"/>.</summary>
    public const string PlacementSwitchOffRemedy =
        "Turn on ExternalAccess__FlaggedUserPlacement__WritesEnabled on the stamp BFF (deployment guide §7.7 step 6, with the " +
        "owner's go for this stamp), then advance this gate: H11c reads the setting back on the production slot.";

    /// <summary>Remedy for a missing or mismatched Billing Administrator role.</summary>
    public const string RoleMissingRemedy =
        "Import a SpaarkeMaster release that carries the Spaarke Billing Administrator role (H6). L2 never creates the role.";
}
