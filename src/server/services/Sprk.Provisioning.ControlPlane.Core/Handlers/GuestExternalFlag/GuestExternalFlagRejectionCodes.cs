// -----------------------------------------------------------------------------
// GuestExternalFlagRejectionCodes.cs
//
// P2 B (H11b) — rejection codes and gate ids of the Model 1 guest external flag step. Each failure is recorded as the
// failure marker "h11b-{code}" (cleared when H11b later succeeds); the manual gates (two for the flag pass, two for the
// P2-C switch write) are real gates whose verifier is H11b, so POST /api/runs/{id}/gates/{gateId}/advance re-runs the step
// once a person has acted.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>H11b rejection codes (§4C: Resumable — every write is read-guarded, a re-run reads and writes nothing new).</summary>
public static class GuestExternalFlagRejectionCodes
{
    /// <summary>The run row was not found.</summary>
    public const string RunNotFound = "external-flag-run-not-found";

    /// <summary>A required upstream value (tenantId, DataverseEnvUrl, ProvisionedUsers) is absent or malformed.</summary>
    public const string MissingUpstreamState = "external-flag-missing-upstream-state";

    /// <summary>The run's tenancy model is neither Model1 nor Model2.</summary>
    public const string InvalidTenancyModel = "external-flag-invalid-tenancy-model";

    /// <summary>The customer directory list is absent or empty (the script refuses this too).</summary>
    public const string CustomerTenantsEmpty = "external-flag-customer-tenants-empty";

    /// <summary>The customer directory list holds the empty GUID.</summary>
    public const string CustomerTenantsEmptyGuid = "external-flag-customer-tenants-empty-guid";

    /// <summary>The customer directory list is malformed.</summary>
    public const string CustomerTenantsInvalid = "external-flag-customer-tenants-invalid";

    /// <summary>The customer directory list holds the stamp's own (Spaarke) directory.</summary>
    public const string CustomerTenantsStampDirectory = "external-flag-customer-tenants-stamp-directory";

    /// <summary>Guests would be flagged but no guest belongs to a listed customer directory (the script refuses -Apply).</summary>
    public const string NoCustomerMatch = "external-flag-no-customer-match";

    /// <summary>Graph returned 403: the L2 Worker lacks CrossTenantInformation.ReadBasic.All.</summary>
    public const string GraphPermissionMissing = "external-flag-graph-permission-missing";

    /// <summary>The L2 Worker could not sign in to Graph.</summary>
    public const string GraphAuthFailed = "external-flag-graph-auth-failed";

    /// <summary>A Dataverse read failed (never treated as "no guests" or "no systemuser").</summary>
    public const string DataverseReadFailed = "external-flag-dataverse-read-failed";

    /// <summary>A write found the row changed since it was listed (412); nothing was overwritten.</summary>
    public const string WriteConflict = "external-flag-write-conflict";

    /// <summary>A write failed.</summary>
    public const string WriteFailed = "external-flag-write-failed";

    /// <summary>A written row did not read back as sprk_isexternal = true.</summary>
    public const string ReadBackMismatch = "external-flag-readback-mismatch";

    /// <summary>A collaborator threw (an infrastructure error); nothing after it ran.</summary>
    public const string InfrastructureError = "external-flag-infrastructure-error";

    /// <summary>Another writer advanced the run between H11b's read and write.</summary>
    public const string ConcurrentWriteConflict = "external-flag-concurrent-write-conflict";

    /// <summary>The run row was deleted while H11b was in flight.</summary>
    public const string RunDeletedDuringWrite = "external-flag-run-deleted-during-write";

    /// <summary>P2-C: ARM refused the external-access switch merge.</summary>
    public const string SwitchWriteFailed = "external-flag-switch-write-failed";

    /// <summary>P2-C: a switch did not read back as "true" on both slots, or the read-back failed (never success).</summary>
    public const string SwitchReadBackMismatch = "external-flag-switch-readback-mismatch";

    /// <summary>P2-C: on a stamp not proven fresh, the external-access settings could not be read.</summary>
    public const string SwitchSettingsReadFailed = "external-flag-switch-settings-read-failed";
}

/// <summary>H11b gate ids.</summary>
public static class GuestExternalFlagGates
{
    /// <summary>
    /// Manual gate: one or more guests could not be classified (missing or disagreeing domains, or the domain does not
    /// resolve) and are not flagged. A person sets sprk_isexternal = true on each outsider (H11b keeps a stored true), then
    /// advances the gate.
    /// </summary>
    public const string GuestUnresolved = "h11b-guest-home-directory-unresolved";

    /// <summary>
    /// Manual gate: a guest in H11's own list has no systemuser in the environment. A person finds why (H11 makes every
    /// guest a systemuser), then advances the gate.
    /// </summary>
    public const string GuestSystemUserMissing = "h11b-guest-systemuser-missing";

    /// <summary>Verified gate: H11b's last pass, with its evidence (counts and per-guest rows, ids only).</summary>
    public const string ExternalFlag = "h11b-guest-external-flag";

    /// <summary>
    /// P2-C manual gate: the stamp is not proven fresh (intake provisionedOn, a business record, or a failed read), so
    /// H11b writes no external-access switch. A person follows deployment guide §7.7 (report-only heartbeats, then steps
    /// 6–8, each switch with the owner's go), then advances; the re-check passes, writing nothing, once all three switches
    /// and step 8 read on, on both slots. Remedy: <see cref="ExternalAccessSwitches.OwnerGoRemedy"/>.
    /// </summary>
    public const string SwitchesOwnerGo = "h11b-external-access-switches-owner-go";

    /// <summary>
    /// P2-C manual gate (uac-r2 condition): an access-marker column is not field-secured, or the state could not be read.
    /// No switch is written. A person runs Set-AccessMarkerFieldSecurity.ps1 -Apply then -Verify (§7.7 step 5), then
    /// advances. Remedy: <see cref="ExternalAccessSwitches.FieldSecurityRemedy"/>.
    /// </summary>
    public const string AccessMarkerFieldSecurity = "h11b-access-marker-field-security-unverified";

    /// <summary>P2-C verified gate: the switch pass's outcome (setting names, slots written, no values).</summary>
    public const string ExternalAccessSwitchesState = "h11b-external-access-switches";
}
