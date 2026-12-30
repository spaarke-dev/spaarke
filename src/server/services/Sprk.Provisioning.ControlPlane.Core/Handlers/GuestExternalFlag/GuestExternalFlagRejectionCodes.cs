// -----------------------------------------------------------------------------
// GuestExternalFlagRejectionCodes.cs
//
// P2 B (H11b) — rejection codes and gate ids of the Model 1 guest external flag step. Each failure is recorded as the
// failure marker "h11b-{code}" (cleared when H11b later succeeds); the manual gates (four for the flag pass, two for the
// P2-C switch write) are real gates whose verifier is H11b, so POST /api/runs/{id}/gates/{gateId}/advance re-runs the step
// once a person has acted (for h11b-other-tenant-guests-review the advance itself is the approval).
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

    /// <summary>
    /// P2-C: the business-record (freshness) probe could not read the environment (a throttle, a server error, a timeout).
    /// Nothing was written; resume re-probes. Not a gate: a gate is for a real finding, and the stamp is never "fresh" on it.
    /// </summary>
    public const string FreshnessReadFailed = "external-flag-freshness-read-failed";

    /// <summary>
    /// Graph's findTenantInformationByDomainName answered with a throttle (429), a server error (5xx) or timed out: the
    /// guest's home directory is not known yet. Nothing was written; resume looks it up again (never "unresolved").
    /// </summary>
    public const string GraphTransient = "external-flag-graph-transient";

    /// <summary>The run's customerStaffSystemUserIds value is malformed (defence in depth: POST /api/runs refuses it first).</summary>
    public const string CustomerStaffIdsInvalid = "external-flag-customer-staff-ids-invalid";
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

    /// <summary>
    /// Manual gate: one or more customer staffers (a guest whose home directory is a customer directory, or a listed
    /// customerStaffSystemUserIds user) hold sprk_isexternal = true. H11b never clears a flag, and turns on no
    /// external-access switch while one is set (the script's -Verify fails on it). Remedy:
    /// <see cref="CustomerFlaggedExternalRemedy"/>.
    /// </summary>
    public const string CustomerGuestFlaggedExternal = "h11b-customer-guest-flagged-external";

    /// <summary>The remedy of <see cref="CustomerGuestFlaggedExternal"/>.</summary>
    public const string CustomerFlaggedExternalRemedy =
        "A customer staffer holds sprk_isexternal = true (listed by systemuser id in this gate's evidence). On Model 1 customer " +
        "staff are internal, and with the flag set the placement switch would move them into the External Collaborators unit. " +
        "A person reviews each one: if the user is customer staff, set the flag back to No in Dataverse; if the user is in " +
        "fact an outsider whose address resolves to a customer directory, correct the user's address or the run's " +
        "customerWorkforceTenantIds. H11b never clears a flag and wrote no external-access switch. Then advance this gate.";

    /// <summary>The remedy of <see cref="GuestUnresolved"/>.</summary>
    public const string GuestUnresolvedRemedy =
        "Each listed guest (by systemuser id) could not be classified. A person decides: an outsider gets sprk_isexternal = " +
        "true in Dataverse (H11b keeps a stored true); customer staff are listed by systemuser id in the run's intake " +
        "customerStaffSystemUserIds (the script's -InternalUserIds; a new run is needed to change intake). Then advance this gate.";

    /// <summary>Verified gate: H11b's last pass, with its evidence (counts and per-guest rows, ids only).</summary>
    public const string ExternalFlag = "h11b-guest-external-flag";

    /// <summary>
    /// P2-C manual gate: the stamp is not proven fresh (intake provisionedOn, a business record, or a discovery that cannot
    /// prove it), so H11b writes no external-access switch. A person follows deployment guide §7.7 (report-only heartbeats,
    /// then steps 5–8, each switch with the owner's go), then advances; the re-check (field security first) passes, writing
    /// nothing, once all three switches read on, on both slots — and step 8 too whenever any guest holds the external flag
    /// (#3943). Remedy: <see cref="ExternalAccessSwitches.OwnerGoRemedy"/>.
    /// </summary>
    public const string SwitchesOwnerGo = "h11b-external-access-switches-owner-go";

    /// <summary>
    /// Manual gate, stamps not proven fresh only: H11b would flag guests whose home directory resolves to a directory that
    /// is neither a customer directory nor one already approved in this run. It stops BEFORE the first flag write of the
    /// pass (nothing written); the evidence lists each such directory id with its guest count (ids and counts only). The
    /// operator checks the directories (a customer directory missing from customerWorkforceTenantIds needs a new run with
    /// it listed), then advances this gate: that advance — recorded on the gate entry, not a mere re-run of H11b — approves
    /// exactly the listed directories, and the next pass flags their guests. A guest of a further directory gates again.
    /// On a proven-fresh stamp no external grant can exist yet, so guests are flagged without this gate.
    /// Remedy: <see cref="OtherTenantGuestsReviewRemedy"/>.
    /// </summary>
    public const string OtherTenantGuestsReview = "h11b-other-tenant-guests-review";

    /// <summary>The remedy of <see cref="OtherTenantGuestsReview"/>.</summary>
    public const string OtherTenantGuestsReviewRemedy =
        "This stamp is not proven fresh, and H11b would flag guests as external whose home directory is not one of the run's " +
        "customer directories (customerWorkforceTenantIds). Nothing was written. Check each listed directory id: if it is a " +
        "customer directory, do NOT advance — start a new run with it in customerWorkforceTenantIds (and the stamp BFF's " +
        "WorkforceIdentity__CustomerTenantIds__N). If every listed directory is an outside organisation, advance this gate: " +
        "the advance approves exactly these directories for this run and the next pass flags their guests. Re-read the listed " +
        "directories (this gate's evidence) immediately before advancing: the advance approves the list as it stands at that " +
        "moment, and a re-run of H11b can rewrite it between your reading and your advance (for example when a guest of a new " +
        "directory joins). A guest of any other directory stops the run here again.";

    /// <summary>
    /// P2-C manual gate (uac-r2 condition): an access-marker column is not field-secured, or the state could not be read.
    /// No switch is written. A person runs Set-AccessMarkerFieldSecurity.ps1 -Apply then -Verify (§7.7 step 5), then
    /// advances. Remedy: <see cref="ExternalAccessSwitches.FieldSecurityRemedy"/>.
    /// </summary>
    public const string AccessMarkerFieldSecurity = "h11b-access-marker-field-security-unverified";

    /// <summary>P2-C verified gate: the switch pass's outcome (setting names, slots written, no values).</summary>
    public const string ExternalAccessSwitchesState = "h11b-external-access-switches";
}
