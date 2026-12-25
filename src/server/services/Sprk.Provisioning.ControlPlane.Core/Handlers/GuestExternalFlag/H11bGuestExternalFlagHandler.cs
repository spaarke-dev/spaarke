// -----------------------------------------------------------------------------
// H11bGuestExternalFlagHandler.cs
//
// L2 CONTROL-PLANE H11b — the Model 1 guest external flag (P2 B). A port of the Model 1 mode of
// scripts/Set-ExternalFlagForB2BGuests.ps1, classifying each guest from both of its addresses.
//
// WHY: on a Model 1 stamp (Dataverse in the Spaarke tenant) the customer's licensed core users are themselves B2B guests
//   (ADR-028 A8/A9), so "#EXT#" alone does not mean external. A blank sprk_isexternal means NOT external everywhere in the
//   BFF, so an outsider guest left blank keeps internal sharing and internal-only messages. H11b sets the flag on every
//   guest whose home directory is not one of the stamp's customer directories.
//
// WHAT (per guest; rules in GuestExternalFlagRules):
//   1. The guests are H11's own list (InterStepState.ProvisionedUsers, B2BGuest) PLUS every #EXT# systemuser of the
//      environment. An H11 guest with no systemuser stops the run at the manual gate h11b-guest-systemuser-missing.
//   2. A systemuser listed in intake customerStaffSystemUserIds (the script's -InternalUserIds) is customer staff. Any
//      other guest: the domain of internalemailaddress and the domain of the UPN must both exist and be valid DNS names;
//      each is resolved with Graph findTenantInformationByDomainName (the Worker's CrossTenantInformation.ReadBasic.All)
//      and the TENANT IDS compared, as the script does. customer = a listed directory (never written); other = any other
//      single directory (sprk_isexternal = true, If-Match the row's ETag, then read back); unresolved = a domain missing
//      or invalid, no directory, or two different directories (never written; reviewed at the manual gate
//      h11b-guest-home-directory-unresolved unless a person already stored true, which is kept). A Graph lookup that got
//      no answer (429, 5xx, timeout) is the Resumable refusal external-flag-graph-transient, never "unresolved".
//   3. Refusals (the script's): customer directories absent, empty, malformed, holding the empty GUID or the stamp's own
//      directory; and guests to flag while no guest resolves BY DOMAIN to a customer directory (a listed
//      customerStaffSystemUserIds entry does not count: it would let a wrong directory list through). Graph 403 fails
//      closed with a remedy naming the missing role (the owner grants it — never L2).
//   3b. On a stamp NOT proven fresh (intake provisionedOn or upgradeOfProvisionedOn, a business record, or a probe that
//      cannot prove it), a guest to flag whose directory no operator has approved in this run stops the run BEFORE the
//      first write at the manual gate h11b-other-tenant-guests-review (directory ids and counts). Only the operator's
//      advance of that gate (GateEntry.AdvanceRequestedAt) approves the listed directories
//      (InterStepState.ExternalFlagApprovedOtherTenantIds); a guest of a further directory gates again. A proven-fresh
//      stamp flags directly.
//   4. Never clears a stored true. In Dataverse it writes nothing but sprk_isexternal = true. A customer staffer already
//      flagged true stops the run at the manual gate h11b-customer-guest-flagged-external (no switch is written).
//   5. P2-C, only after a clean Model 1 pass (ExternalAccessSwitchStep): the access-marker field security is checked on
//      every path; on a PROVEN-fresh stamp the three external-access switches (ExternalAccessSwitches.WrittenByL2) are
//      turned on on the stamp BFF's two slots through H4b's settings writer, then read back. A stamp not proven fresh
//      stops at the manual gate h11b-external-access-switches-owner-go until a person has turned them on (and §7.7 step 8
//      whenever any guest holds the flag — written by this run, an earlier run or a person); an unsecured or unreadable
//      marker lock stops at h11b-access-marker-field-security-unverified. Neither writes. The §7.7 step 8 setting is
//      never written by L2 (held until #3861).
//
// CLEAN PASS: InterStepState.ExternalFlagCleanPass = true only when H11b completes a Model 1 pass with no unresolved
//   guest left for review, no missing systemuser, no flagged customer staffer and no refusal; false on a Model 2 skip and
//   on every stop (a switch gate included). Read it through GuestExternalFlagCleanPass.IsClean(run).
//   InterStepState.ExternalFlagWrittenSystemUserIds keeps every flag written in the run, across passes. It is recorded
//   and saved BEFORE the PATCH (fail closed): an id whose write never landed only makes §7.7 step 8 required.
//   InterStepState.ExternalFlagOtherTenantsUnderReview / ExternalFlagApprovedOtherTenantIds: the directory ids the
//   pending other-directory review lists, and those an operator's advance approved (kept across passes).
//
// DAG: [H11b] = { H11 } (through H11: H6/H7, so the package's tables exist). H13 names H11b directly.
// MODEL 2: skipped with a logged reason (completes, not clean). No other Model 2 behaviour.
// AUTH: the L2 Worker (DefaultAzureCredential, TenantId = the run's tenantId) — the identity H11 makes the guests'
//   systemusers with (PRQ-C-09) and the one holding the Graph role. The switch write uses H4b's ArmClient (the shared
//   UAMI-pinned credential, Owner on the customer subscription). No secret.
// IDEMPOTENCY: Level 3 key guest-external-flag-{customerId}. A gate is not a completion, so advancing it re-runs H11b,
//   which re-reads every row and writes only what is still owed.
// DIAGNOSTICS name a guest by systemuser id / Entra object id only, never by name, email or UPN (D15).
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H11bGuestExternalFlagHandler : IProvisioningHandler
{
    /// <summary>Handler identifier.</summary>
    public const string HandlerIdentifier = HandlerIds.H11b;

    /// <summary>Non-secret parameter key carrying the stamp's Entra tenant id (§4D I1).</summary>
    public const string TenantIdParameterKey = "tenantId";

    private readonly IProvisioningRunRepository _repository;
    private readonly IGuestSystemUserStore _store;
    /// <summary>Non-secret parameter key carrying the customer's subscription id (the stamp BFF's subscription).</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    private readonly IDomainTenantResolver _resolver;
    private readonly ExternalAccessSwitchStep _switches;
    private readonly ReservedTenantsOptions _reservedTenants;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<H11bGuestExternalFlagHandler> _logger;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    /// <summary>Constructs the handler.</summary>
    public H11bGuestExternalFlagHandler(
        IProvisioningRunRepository repository,
        IGuestSystemUserStore store,
        IDomainTenantResolver resolver,
        IExternalAccessSwitchDataverseReader switchDataverse,
        IAppServiceSettingsWriter settingsWriter,
        IAppServiceSettingsReader settingsReader,
        IOptions<ReservedTenantsOptions> reservedTenants,
        TimeProvider timeProvider,
        ILogger<H11bGuestExternalFlagHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(switchDataverse);
        ArgumentNullException.ThrowIfNull(settingsWriter);
        ArgumentNullException.ThrowIfNull(settingsReader);
        ArgumentNullException.ThrowIfNull(reservedTenants);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _repository = repository;
        _store = store;
        _resolver = resolver;
        _switches = new ExternalAccessSwitchStep(switchDataverse, settingsWriter, settingsReader, logger);
        _reservedTenants = reservedTenants.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary><c>guest-external-flag-{customerId}</c>.</summary>
    internal static string BuildIdempotencyKey(string customerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        return $"guest-external-flag-{customerId}";
    }

    /// <inheritdoc/>
    public async Task<HandlerResult> HandleAsync(HandlerEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.CustomerId);
        if (!string.Equals(envelope.HandlerId, HandlerIdentifier, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"H11bGuestExternalFlagHandler invoked with mismatched HandlerId '{envelope.HandlerId}' (expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("H11b guest external flag starting: runId={RunId} customerId={CustomerId}",
            envelope.RunId, envelope.CustomerId);

        var read = await _repository.ReadRunAsync(envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.RunNotFound,
                $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }
        var run = read.Run;
        var etag = read.ETag;
        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId);
        if (run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation("H11b idempotent no-op: runId={RunId} idempotencyKey={IdempotencyKey}", envelope.RunId, idempotencyKey);
            return new HandlerResult.Success(idempotencyKey);
        }

        // (1) Model. Model 2 (Dataverse in the customer's own tenant) is out of scope for this step: skipped, not clean.
        if (!TenancyModelParser.TryParse(run.TenancyModel, out var model))
        {
            return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.InvalidTenancyModel,
                $"Run tenancyModel '{run.TenancyModel}' is not one of {TenancyModelParser.FormatExpectedValues()}. Nothing was read or written.",
                null, cancellationToken).ConfigureAwait(false);
        }
        if (model == TenancyModel.Model2)
        {
            const string reason = "Model 2: the guest external flag step is a Model 1 step (the customer's core users are B2B " +
                "guests only on a Model 1 stamp); skipped, nothing read or written. Not a clean pass.";
            const string switchReason = "Model 2: no clean flag pass, so no external-access switch is written (deployment " +
                "guide §7.7 applies to the stamp by hand).";
            _logger.LogInformation("H11b skipped: runId={RunId} reason={Reason} switches={SwitchReason}",
                envelope.RunId, reason, switchReason);
            return await CompleteAsync(run, etag, idempotencyKey, envelope, clean: false,
                new { skipped = true, reason }, cancellationToken,
                new { outcome = "skipped", reason = switchReason, switchesWritten = 0 }).ConfigureAwait(false);
        }

        // (2) Upstream state — each refused before any Dataverse or Graph call.
        var parameters = run.Parameters.NonSecret;
        if (!parameters.TryGetValue(TenantIdParameterKey, out var tenantId) || !Guid.TryParse(tenantId, out var stampTenant)
            || stampTenant == Guid.Empty)
        {
            return await FailMissingAsync(run, etag,
                "Run parameter 'tenantId' must be the stamp's directory id (a GUID): it is refused as a customer directory and " +
                "is the tenant H11b signs in to.", cancellationToken).ConfigureAwait(false);
        }
        var environmentUrl = run.InterStepState.DataverseEnvUrl;
        if (string.IsNullOrWhiteSpace(environmentUrl))
        {
            return await FailMissingAsync(run, etag,
                "InterStepState.dataverseEnvUrl (H5) is absent: H11b reads the guests' systemusers there.", cancellationToken)
                .ConfigureAwait(false);
        }
        // P2-C: the stamp BFF whose external-access switches H11b writes or reads (H4b's inputs).
        if (!parameters.TryGetValue(SubscriptionIdParameterKey, out var subscriptionId) || string.IsNullOrWhiteSpace(subscriptionId))
        {
            return await FailMissingAsync(run, etag,
                "Run parameter 'subscriptionId' is absent: H11b writes or reads the stamp BFF's external-access switches there.",
                cancellationToken).ConfigureAwait(false);
        }
        var resourceGroupName = run.InterStepState.ResourceGroupName;
        var appServiceName = run.InterStepState.AppServiceName;
        if (string.IsNullOrWhiteSpace(resourceGroupName) || string.IsNullOrWhiteSpace(appServiceName))
        {
            return await FailMissingAsync(run, etag,
                "InterStepState.resourceGroupName / appServiceName (H2a) is absent: H11b writes or reads the stamp BFF's " +
                "external-access switches there.", cancellationToken).ConfigureAwait(false);
        }
        if (!Guid.TryParse(_reservedTenants.SpaarkeTenantId?.Trim(), out var spaarkeTenant) || spaarkeTenant == Guid.Empty)
        {
            return await FailMissingAsync(run, etag,
                "ReservedTenants:SpaarkeTenantId is not a GUID: H11b refuses Spaarke's own directory as a customer directory " +
                "and cannot check that without it.", cancellationToken).ConfigureAwait(false);
        }
        parameters.TryGetValue(IntakeParameterCatalog.CustomerWorkforceTenantIds, out var customerTenantsValue);
        var tenantList = GuestExternalFlagRules.ParseCustomerTenantIds(customerTenantsValue, stampTenant, spaarkeTenant);
        if (tenantList is CustomerTenantListOutcome.Refused refused)
        {
            return await FailAsync(run, etag, refused.RejectionCode, refused.Diagnostic, null, cancellationToken).ConfigureAwait(false);
        }
        var customerTenants = ((CustomerTenantListOutcome.Valid)tenantList).TenantIds;
        // Optional: guests a person confirmed are customer staff (the script's -InternalUserIds). Same rule as POST /api/runs.
        parameters.TryGetValue(IntakeParameterCatalog.CustomerStaffSystemUserIds, out var customerStaffValue);
        IReadOnlySet<Guid> customerStaff;
        switch (CustomerStaffSystemUsersRule.Validate(customerStaffValue))
        {
            case CustomerStaffSystemUsersOutcome.Invalid staffInvalid:
                return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.CustomerStaffIdsInvalid,
                    $"{staffInvalid.Diagnostic} Nothing was read or written.", null, cancellationToken).ConfigureAwait(false);
            case CustomerStaffSystemUsersOutcome.Valid staffValid:
                customerStaff = staffValid.SystemUserIds.ToHashSet();
                break;
            default:
                customerStaff = new HashSet<Guid>();
                break;
        }
        var provisioned = run.InterStepState.ProvisionedUsers;
        if (provisioned is null)
        {
            return await FailMissingAsync(run, etag,
                "InterStepState.provisionedUsers (H11) is absent: H11b starts from H11's own guest list.", cancellationToken)
                .ConfigureAwait(false);
        }
        var h11Guests = provisioned
            .Where(p => string.Equals(p.IdentityPreset, UserProvisioningIntake.B2BGuest, StringComparison.Ordinal))
            .ToList();

        try
        {
            var switchTarget = new ExternalAccessSwitchTarget(environmentUrl!, stampTenant.ToString("D"), subscriptionId.Trim(),
                resourceGroupName!, appServiceName!);
            return await RunPassAsync(run, etag, idempotencyKey, envelope, switchTarget, customerTenants, customerStaff, h11Guests,
                stopwatch, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "H11b infrastructure fault: runId={RunId}", envelope.RunId);
            return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.InfrastructureError,
                $"Guest external flag infrastructure error: {ex.GetType().Name}: {ex.Message}. Every write is If-Match on the " +
                "listed row and only ever sets true — resuming re-runs H11b safely.", null, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HandlerResult> RunPassAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        HandlerEnvelope envelope,
        ExternalAccessSwitchTarget switchTarget,
        IReadOnlySet<Guid> customerTenants,
        IReadOnlySet<Guid> customerStaff,
        IReadOnlyList<ProvisionedUserRecord> h11Guests,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var tenantId = switchTarget.TenantId;
        var environmentUrl = switchTarget.EnvironmentUrl;
        // An operator's advance of the other-directory review gate approves the directories it listed (saved with this
        // pass's outcome, whatever it is).
        ConsumeOtherTenantApproval(run);

        // (3) Every #EXT# systemuser of the environment.
        var listed = await _store.ListGuestSystemUsersAsync(environmentUrl, tenantId, cancellationToken).ConfigureAwait(false);
        if (listed is GuestSystemUserListOutcome.Failure listFailure)
        {
            return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.DataverseReadFailed,
                $"Listing the environment's guest systemusers failed: {listFailure.Diagnostic}. Nothing was written.", null,
                cancellationToken).ConfigureAwait(false);
        }
        var guests = new Dictionary<Guid, GuestSystemUser>();
        foreach (var user in ((GuestSystemUserListOutcome.Listed)listed).Users)
        {
            guests[user.SystemUserId] = user;
        }

        // (4) H11's own guests: each must have a systemuser (one H11 made). A guest whose row is not among the #EXT# rows
        //     is still classified (its UPN then has no #EXT# address, so it is unresolved — never skipped).
        var missing = new List<object>();
        foreach (var guest in h11Guests)
        {
            var recordedId = Guid.TryParse(guest.DataverseSystemUserId, out var sid) && sid != Guid.Empty ? sid : (Guid?)null;
            var objectId = Guid.TryParse(guest.UserId, out var oid) && oid != Guid.Empty ? oid : (Guid?)null;
            GuestSystemUser? row = null;
            if (recordedId is { } byRecorded && guests.TryGetValue(byRecorded, out var listedRow))
            {
                row = listedRow;
            }
            else if (recordedId is null && objectId is { } byObject)
            {
                row = guests.Values.FirstOrDefault(u => u.AzureObjectId == byObject);
            }

            if (row is null)
            {
                GuestSystemUserLookupOutcome lookup = recordedId is { } id
                    ? await _store.GetAsync(environmentUrl, tenantId, id, cancellationToken).ConfigureAwait(false)
                    : objectId is { } o
                        ? await _store.FindByAzureObjectIdAsync(environmentUrl, tenantId, o, cancellationToken).ConfigureAwait(false)
                        : new GuestSystemUserLookupOutcome.NotFound();
                switch (lookup)
                {
                    case GuestSystemUserLookupOutcome.Failure lookupFailure:
                        return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.DataverseReadFailed,
                            $"Reading the systemuser of H11 guest (Entra object {guest.UserId}) failed: {lookupFailure.Diagnostic}. " +
                            "Nothing was written.", null, cancellationToken).ConfigureAwait(false);
                    case GuestSystemUserLookupOutcome.NotFound:
                        missing.Add(new
                        {
                            entraObjectId = guest.UserId,
                            dataverseSystemUserId = guest.DataverseSystemUserId,
                            reason = "no systemuser"
                        });
                        continue;
                    case GuestSystemUserLookupOutcome.Found found:
                        row = found.User;
                        break;
                }
            }

            if (objectId is { } expected && row!.AzureObjectId is { } actual && actual != expected)
            {
                missing.Add(new
                {
                    entraObjectId = guest.UserId,
                    dataverseSystemUserId = guest.DataverseSystemUserId,
                    reason = $"the recorded systemuser {row.SystemUserId:D} belongs to another Entra object"
                });
                continue;
            }
            guests[row!.SystemUserId] = row;
        }

        // (5) Classify every guest, before anything is written. A listed customerStaffSystemUserIds user is customer staff
        //     (the script's -InternalUserIds). Otherwise both domains (internalemailaddress, UPN) are resolved and their
        //     TENANT IDS compared, as the script does: one directory classifies normally, two are unresolved.
        var domainCache = new Dictionary<string, DomainTenantOutcome>(StringComparer.Ordinal);
        var rows = new List<GuestRow>(guests.Count);
        foreach (var user in guests.Values.OrderBy(u => u.SystemUserId))
        {
            GuestClass guestClass;
            Guid? homeTenant = null;
            string reason;
            if (customerStaff.Contains(user.SystemUserId))
            {
                rows.Add(new GuestRow(user, GuestClass.Customer, null, "confirmed customer staff (customerStaffSystemUserIds)",
                    GuestExternalFlagRules.ActionFor(GuestClass.Customer, user.IsExternal)));
                continue;
            }
            var check = GuestExternalFlagRules.CheckDomains(user);
            if (check.Domains.Count == 0)
            {
                rows.Add(new GuestRow(user, GuestClass.Unresolved, null, check.UnresolvedReason ?? "no usable domain",
                    GuestExternalFlagRules.ActionFor(GuestClass.Unresolved, user.IsExternal)));
                continue;
            }

            var homeTenants = new List<Guid>(check.Domains.Count);
            string? unresolvedReason = null;
            foreach (var domain in check.Domains)
            {
                if (!domainCache.TryGetValue(domain, out var outcome))
                {
                    outcome = await _resolver.ResolveAsync(domain, tenantId, cancellationToken).ConfigureAwait(false);
                    domainCache[domain] = outcome;
                }
                switch (outcome)
                {
                    case DomainTenantOutcome.Forbidden forbidden:
                        return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.GraphPermissionMissing,
                            $"Microsoft Graph refused findTenantInformationByDomainName (403): the L2 Worker identity lacks the " +
                            $"application role {ControlPlaneGraphAppRoles.CrossTenantInformationReadBasicAll} " +
                            "(ControlPlaneGraphAppRoles.cs). The owner grants it to the Worker (scripts/provisioning/" +
                            "Grant-ControlPlaneIdentity.ps1, a live Entra step that needs the owner's OK); L2 never grants it " +
                            $"itself. Then resume. Nothing was written. Graph: {forbidden.Detail}",
                            null, cancellationToken).ConfigureAwait(false);
                    case DomainTenantOutcome.AuthFailed authFailed:
                        return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.GraphAuthFailed,
                            $"The L2 Worker could not sign in to Microsoft Graph: {authFailed.Detail}. Nothing was written.",
                            null, cancellationToken).ConfigureAwait(false);
                    case DomainTenantOutcome.Transient transient:
                        return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.GraphTransient,
                            $"Microsoft Graph findTenantInformationByDomainName gave no answer for the domain of systemuser " +
                            $"{user.SystemUserId:D}: {transient.Detail}. The guest is not treated as unresolved. Nothing was " +
                            "written (every guest is classified before any write). Resume looks it up again.",
                            null, cancellationToken).ConfigureAwait(false);
                    case DomainTenantOutcome.Resolved resolved when resolved.TenantId != Guid.Empty:
                        homeTenants.Add(resolved.TenantId);
                        break;
                    case DomainTenantOutcome.NotResolved notResolved:
                        unresolvedReason ??= $"an email domain does not resolve to a directory: {notResolved.Reason}";
                        break;
                    default:
                        unresolvedReason ??= "an email domain resolved to no directory id";
                        break;
                }
            }

            if (unresolvedReason is not null)
            {
                guestClass = GuestClass.Unresolved;
                reason = unresolvedReason;
            }
            else if (homeTenants.Distinct().Count() != 1)
            {
                guestClass = GuestClass.Unresolved;
                reason = "internalemailaddress and the user principal name resolve to different directories";
            }
            else
            {
                homeTenant = homeTenants[0];
                guestClass = GuestExternalFlagRules.ClassOf(homeTenants[0], customerTenants);
                reason = guestClass == GuestClass.Customer ? "home directory is a customer directory" : "home directory is not a customer directory";
            }
            rows.Add(new GuestRow(user, guestClass, homeTenant, reason, GuestExternalFlagRules.ActionFor(guestClass, user.IsExternal)));
        }
        var staff = new StaffReport(
            customerStaff.Where(guests.ContainsKey).OrderBy(id => id).Select(id => id.ToString("D")).ToList(),
            customerStaff.Where(id => !guests.ContainsKey(id)).OrderBy(id => id).Select(id => id.ToString("D")).ToList());
        if (staff.NotGuests.Count > 0)
        {
            _logger.LogWarning(
                "H11b: {Count} customerStaffSystemUserIds entr(ies) are not guests of the environment (reported, not an error): runId={RunId}",
                staff.NotGuests.Count, envelope.RunId);
        }

        var toSet = rows.Where(r => r.Action == GuestAction.SetExternal).ToList();
        // Only a guest whose home directory RESOLVED (by domain) to a listed customer directory proves the list right. A
        // customerStaffSystemUserIds entry is Customer by a person's word, not by resolution: counted here, one listed id
        // would let a wrong customerWorkforceTenantIds flag every real customer staffer.
        var customerCount = rows.Count(r => r.Class == GuestClass.Customer && r.HomeTenantId is not null);
        var review = rows.Where(r => r.Action == GuestAction.ReviewUnresolved).ToList();
        var customerFlagged = rows.Count(r => r.Action == GuestAction.ReviewCustomerFlaggedExternal);

        // (6) The script's -Apply guard: guests to flag but none resolves to a customer directory — the list is likely wrong.
        if (toSet.Count > 0 && customerCount == 0)
        {
            return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.NoCustomerMatch,
                $"{toSet.Count} guest(s) would be flagged external, yet no guest's home directory resolves (by domain) to the " +
                "listed customer directories (customerStaffSystemUserIds entries do not count). Check customerWorkforceTenantIds " +
                "against the stamp BFF's WorkforceIdentity__CustomerTenantIds__N. Nothing was written.",
                Evidence(rows, missing, staff, written: []), cancellationToken).ConfigureAwait(false);
        }

        // (6b) On a stamp NOT proven fresh, a guest of a non-customer directory no operator has approved in this run is
        //      reviewed BEFORE the first write of the pass (the gate h11b-other-tenant-guests-review; nothing written). Fresh
        //      is probed only when such a guest exists; a probe with no answer is a Resumable refusal (never fresh). On a
        //      proven-fresh stamp no external grant can exist yet, so the guest is flagged directly, as before.
        StampFreshness? freshness = null;
        var approvedTenants = ApprovedOtherTenants(run);
        var toReview = toSet
            .GroupBy(r => r.HomeTenantId)
            .Where(g => g.Key is not { } homeTenant || !approvedTenants.Contains(homeTenant))
            .Select(g => new OtherTenantCount(g.Key?.ToString("D") ?? "unknown", g.Count()))
            .OrderBy(t => t.TenantId, StringComparer.Ordinal)
            .ToList();
        if (toReview.Count > 0)
        {
            freshness = await _switches.ProbeFreshnessAsync(run, switchTarget, cancellationToken).ConfigureAwait(false);
            switch (freshness)
            {
                case StampFreshness.Refused probeRefused:
                    return await FailAsync(run, etag, probeRefused.RejectionCode, probeRefused.Diagnostic,
                        Evidence(rows, missing, staff, written: []), cancellationToken).ConfigureAwait(false);
                case StampFreshness.NotFresh notFresh:
                    stopwatch.Stop();
                    _logger.LogWarning(
                        "H11b stopped at the other-directory review gate: runId={RunId} directories={Directories} guests={Guests} written=0 durationMs={DurationMs}",
                        envelope.RunId, toReview.Count, toReview.Sum(t => t.Guests), stopwatch.ElapsedMilliseconds);
                    return await GateAsync(run, etag, idempotencyKey, review.Count > 0, missing.Count > 0, customerFlagged > 0,
                        Evidence(rows, missing, staff, written: []), cancellationToken,
                        new OtherTenantReview(toReview, notFresh.Reason)).ConfigureAwait(false);
            }
        }

        // (7) Write sprk_isexternal = true on each outsider not yet flagged (If-Match the listed row), then read it back.
        //     Every id is recorded for the run and the record SAVED before the first PATCH (fail closed): a PATCH that commits
        //     in Dataverse but answers a timeout or 5xx, a cancellation mid-PATCH or a lost worker would otherwise leave the
        //     flag unrecorded, and the next pass — reading the row true, so writing nothing — would let the owner-go re-check
        //     complete without §7.7 step 8 (#3943). An id recorded for a write that never landed only makes step 8 required.
        if (toSet.Count > 0)
        {
            foreach (var row in toSet)
            {
                RecordFlagWritten(run, row.User.SystemUserId);
            }
            var recorded = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
            switch (recorded)
            {
                case ReplaceRunResult.Success saved:
                    etag = saved.ETag;
                    break;
                case ReplaceRunResult.Conflict conflict:
                    return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.ConcurrentWriteConflict,
                        $"Concurrent write advanced run '{run.RunId}' before H11b could record the flags it is about to write. " +
                        $"Winning status: {conflict.Current.Run.Status}. Nothing was written. Resume re-runs H11b.");
                case ReplaceRunResult.NotFound:
                    return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.RunDeletedDuringWrite,
                        $"ProvisioningRun '{run.RunId}' was deleted before H11b could record the flags it is about to write. " +
                        "Nothing was written.");
            }
        }
        var written = new List<Guid>();
        foreach (var row in toSet)
        {
            var user = row.User;
            if (string.IsNullOrWhiteSpace(user.ETag))
            {
                return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.WriteFailed,
                    $"Systemuser {user.SystemUserId:D} was listed without an ETag; H11b writes only If-Match the listed row.",
                    Evidence(rows, missing, staff, written), cancellationToken).ConfigureAwait(false);
            }
            var write = await _store.SetExternalAsync(environmentUrl, tenantId, user.SystemUserId, user.ETag!, cancellationToken)
                .ConfigureAwait(false);
            switch (write)
            {
                case ExternalFlagWriteOutcome.PreconditionFailed conflict:
                    return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.WriteConflict,
                        $"Systemuser {user.SystemUserId:D} changed since it was listed (412) and was not overwritten: " +
                        $"{conflict.Diagnostic}. Resume re-lists and re-checks it.", Evidence(rows, missing, staff, written), cancellationToken)
                        .ConfigureAwait(false);
                case ExternalFlagWriteOutcome.Failure failure:
                    return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.WriteFailed,
                        $"Setting sprk_isexternal on systemuser {user.SystemUserId:D} failed: {failure.Diagnostic}.",
                        Evidence(rows, missing, staff, written), cancellationToken).ConfigureAwait(false);
            }

            var readBack = await _store.GetAsync(environmentUrl, tenantId, user.SystemUserId, cancellationToken).ConfigureAwait(false);
            if (readBack is not GuestSystemUserLookupOutcome.Found { User.IsExternal: true })
            {
                var detail = readBack switch
                {
                    GuestSystemUserLookupOutcome.Failure f => $"the read-back failed: {f.Diagnostic}",
                    GuestSystemUserLookupOutcome.NotFound => "the row is gone",
                    _ => "it does not read back as true",
                };
                return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.ReadBackMismatch,
                    $"Systemuser {user.SystemUserId:D} was written but {detail}.", Evidence(rows, missing, staff, written), cancellationToken)
                    .ConfigureAwait(false);
            }
            written.Add(user.SystemUserId);
        }

        var evidence = Evidence(rows, missing, staff, written);
        stopwatch.Stop();
        // A customer staffer already flagged true is a finding, not a clean pass: with the placement switch on, the flag
        // would move them into the External Collaborators unit. H11b never clears it and writes no switch; a person reviews.
        if (review.Count > 0 || missing.Count > 0 || customerFlagged > 0)
        {
            _logger.LogWarning(
                "H11b stopped at a manual gate: runId={RunId} unresolved={Unresolved} missingSystemUsers={Missing} customerFlaggedExternal={CustomerFlagged} written={Written} durationMs={DurationMs}",
                envelope.RunId, review.Count, missing.Count, customerFlagged, written.Count, stopwatch.ElapsedMilliseconds);
            return await GateAsync(run, etag, idempotencyKey, review.Count > 0, missing.Count > 0, customerFlagged > 0, evidence,
                cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "H11b guest external flag clean: runId={RunId} guests={Guests} written={Written} durationMs={DurationMs}",
            envelope.RunId, rows.Count, written.Count, stopwatch.ElapsedMilliseconds);

        // (8) P2-C: the flag pass is clean (check 1) — now the external-access switches (freshness, field security, then the
        //     write or the owner-go re-check). "Flagged this run" spans every pass of the run, not only this one. On a stamp
        //     not proven fresh §7.7 step 8 is required whenever ANY guest holds the flag — a row already true (an earlier run,
        //     a person, a kept decision) as much as one this run wrote — so a later run, a hand-set flag or a step 8 a
        //     redeploy wiped never lets the owner-go re-check complete without it.
        var flaggedThisRun = run.InterStepState.ExternalFlagWrittenSystemUserIds is { Count: > 0 };
        var externalGuests = rows.Count(r => r.User.IsExternal == true) + written.Count;
        //     A verdict probed in (6b) predates this pass's flag writes: with any flag written, the step probes again
        //     immediately before the switch write (K2).
        var switches = await _switches.RunAsync(run, switchTarget, new Step8Basis(flaggedThisRun, externalGuests), freshness,
            flagsWrittenThisPass: written.Count > 0, cancellationToken).ConfigureAwait(false);
        switch (switches)
        {
            case ExternalAccessSwitchOutcome.Gate gate:
                return await SwitchGateAsync(run, etag, idempotencyKey, gate, cancellationToken).ConfigureAwait(false);
            case ExternalAccessSwitchOutcome.Refused refusedSwitch:
                return await FailAsync(run, etag, refusedSwitch.RejectionCode, refusedSwitch.Diagnostic, null, cancellationToken)
                    .ConfigureAwait(false);
            case ExternalAccessSwitchOutcome.Written ws:
                return await CompleteAsync(run, etag, idempotencyKey, envelope, clean: true, evidence, cancellationToken, ws.Evidence,
                    switchChecksPassed: true).ConfigureAwait(false);
            case ExternalAccessSwitchOutcome.OwnerGoComplete done:
                return await CompleteAsync(run, etag, idempotencyKey, envelope, clean: true, evidence, cancellationToken, done.Evidence,
                    switchChecksPassed: true).ConfigureAwait(false);
            default:
                throw new System.Diagnostics.UnreachableException("ExternalAccessSwitchOutcome union changed — update H11b.");
        }
    }

    /// <summary>
    /// Adds <paramref name="systemUserId"/> to the run's record of flags H11b wrote (ids only, no duplicates) — called
    /// before the write is attempted, so the record may hold an id whose write did not land (fail closed).
    /// </summary>
    private static void RecordFlagWritten(ProvisioningRun run, Guid systemUserId)
    {
        var id = systemUserId.ToString("D");
        var list = run.InterStepState.ExternalFlagWrittenSystemUserIds ??= new List<string>();
        if (!list.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(id);
        }
    }

    /// <summary>
    /// A P2-C switch gate: the flag pass was clean, but no switch is written. WaitingOnGate with <paramref name="gate"/>'s
    /// gate Pending. A gate is Verified only by its OWN check passing: the owner-go gate is reached only after field security
    /// passed (so that gate is Verified); a field-security stop leaves the owner-go gate as it was (its re-check never ran).
    /// The guest review gates are Verified: this pass's flag checks passed. Not a completion: advancing re-runs H11b.
    /// </summary>
    private async Task<HandlerResult> SwitchGateAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        ExternalAccessSwitchOutcome.Gate gate,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var element = ToElement(gate.Evidence);
        run.Status = RunStatus.WaitingOnGate;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = null;
        run.InterStepState.ExternalFlagCleanPass = false;
        SetReviewGate(run, GuestExternalFlagGates.GuestUnresolved, pending: false, element, now);
        SetReviewGate(run, GuestExternalFlagGates.GuestSystemUserMissing, pending: false, element, now);
        SetReviewGate(run, GuestExternalFlagGates.CustomerGuestFlaggedExternal, pending: false, element, now);
        ClearOtherTenantReview(run, element, now);
        if (string.Equals(gate.GateId, GuestExternalFlagGates.AccessMarkerFieldSecurity, StringComparison.Ordinal))
        {
            SetReviewGate(run, GuestExternalFlagGates.AccessMarkerFieldSecurity, pending: true, element, now);
        }
        else if (string.Equals(gate.GateId, GuestExternalFlagGates.SwitchesOwnerGo, StringComparison.Ordinal))
        {
            SetReviewGate(run, GuestExternalFlagGates.AccessMarkerFieldSecurity, pending: false, element, now);
            SetReviewGate(run, GuestExternalFlagGates.SwitchesOwnerGo, pending: true, element, now);
        }
        else
        {
            throw new UnreachableException($"Unknown H11b switch gate '{gate.GateId}'.");
        }
        _logger.LogWarning("H11b stopped at a manual gate: runId={RunId} gate={GateId} switchesWritten=0", run.RunId, gate.GateId);

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H11b read and WaitingOnGate write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resume re-runs H11b.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H11b was writing WaitingOnGate.");
        }
        return new HandlerResult.Success(idempotencyKey);
    }

    private sealed record GuestRow(GuestSystemUser User, GuestClass Class, Guid? HomeTenantId, string Reason, GuestAction Action);

    /// <summary>The intake customerStaffSystemUserIds as this pass found them (ids only): listed guests, and listed ids that are not guests.</summary>
    private sealed record StaffReport(IReadOnlyList<string> Listed, IReadOnlyList<string> NotGuests);

    /// <summary>The pass's evidence: counts and per-guest rows by id (never name, email or UPN — D15).</summary>
    private static object Evidence(
        IReadOnlyList<GuestRow> rows, IReadOnlyList<object> missing, StaffReport staff, IReadOnlyList<Guid> written) => new
        {
            guests = rows.Count,
            customer = rows.Count(r => r.Class == GuestClass.Customer),
            other = rows.Count(r => r.Class == GuestClass.Other),
            unresolved = rows.Count(r => r.Class == GuestClass.Unresolved),
            toReview = rows.Count(r => r.Action == GuestAction.ReviewUnresolved),
            customerFlaggedExternal = rows.Count(r => r.Action == GuestAction.ReviewCustomerFlaggedExternal),
            customerFlaggedExternalSystemUserIds = rows.Where(r => r.Action == GuestAction.ReviewCustomerFlaggedExternal)
            .Select(r => r.User.SystemUserId.ToString("D")).ToList(),
            customerStaffListed = staff.Listed,
            customerStaffIdsNotGuests = staff.NotGuests,
            written = written.Select(w => w.ToString("D")).ToList(),
            missingSystemUsers = missing,
            rows = rows.Select(r => new
            {
                systemUserId = r.User.SystemUserId.ToString("D"),
                entraObjectId = r.User.AzureObjectId?.ToString("D"),
                @class = r.Class.ToString(),
                homeTenantId = r.HomeTenantId?.ToString("D"),
                reason = r.Reason,
                action = r.Action.ToString(),
                isDisabled = r.User.IsDisabled,
            }).ToList(),
        };

    private async Task<HandlerResult> GateAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        bool unresolved,
        bool missingSystemUsers,
        bool customerFlaggedExternal,
        object evidence,
        CancellationToken cancellationToken,
        OtherTenantReview? otherTenants = null)
    {
        var now = _timeProvider.GetUtcNow();
        var element = ToElement(evidence);
        run.Status = RunStatus.WaitingOnGate;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = null;
        run.InterStepState.ExternalFlagCleanPass = false;
        SetReviewGate(run, GuestExternalFlagGates.GuestUnresolved, unresolved,
            unresolved ? ToElement(new { remedy = GuestExternalFlagGates.GuestUnresolvedRemedy, pass = evidence }) : element, now);
        SetReviewGate(run, GuestExternalFlagGates.GuestSystemUserMissing, missingSystemUsers, element, now);
        SetReviewGate(run, GuestExternalFlagGates.CustomerGuestFlaggedExternal, customerFlaggedExternal,
            customerFlaggedExternal
                ? ToElement(new { remedy = GuestExternalFlagGates.CustomerFlaggedExternalRemedy, switchesWritten = 0, pass = evidence })
                : element,
            now);
        if (otherTenants is not null)
        {
            // A NEW Pending entry (so no earlier advance mark carries over), listing directory ids and counts only (D15).
            // The run records exactly these ids: the operator's advance of this entry approves them and nothing else.
            run.InterStepState.ExternalFlagOtherTenantsUnderReview = otherTenants.Tenants.Select(t => t.TenantId).ToList();
            SetReviewGate(run, GuestExternalFlagGates.OtherTenantGuestsReview, pending: true, ToElement(new
            {
                remedy = GuestExternalFlagGates.OtherTenantGuestsReviewRemedy,
                notFresh = otherTenants.NotFresh,
                otherTenants = otherTenants.Tenants.Select(t => new { tenantId = t.TenantId, guests = t.Guests }).ToList(),
                otherTenantCount = otherTenants.Tenants.Count,
                guestsToFlag = otherTenants.Tenants.Sum(t => t.Guests),
                approvedOtherTenantIds = run.InterStepState.ExternalFlagApprovedOtherTenantIds?.ToList() ?? [],
                written = 0,
                switchesWritten = 0,
            }), now);
        }
        else
        {
            ClearOtherTenantReview(run, element, now);
        }

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H11b read and WaitingOnGate write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resume re-runs H11b.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H11b was writing WaitingOnGate.");
        }
        // Not a completion: no CompletedPhase. The operator acts, then advances the gate, which re-runs H11b.
        return new HandlerResult.Success(idempotencyKey);
    }

    /// <summary>
    /// The other-directory review gate's condition does not hold in this pass (every guest to flag is of an approved
    /// directory, the stamp is proven fresh, or there is none): an earlier Pending entry is Verified and the run no longer
    /// records ids under review.
    /// </summary>
    private static void ClearOtherTenantReview(ProvisioningRun run, JsonElement evidence, DateTimeOffset now)
    {
        SetReviewGate(run, GuestExternalFlagGates.OtherTenantGuestsReview, pending: false, evidence, now);
        run.InterStepState.ExternalFlagOtherTenantsUnderReview = null;
    }

    /// <summary>
    /// Consumes an operator's approval of <see cref="GuestExternalFlagGates.OtherTenantGuestsReview"/>. Approves ONLY when
    /// the gate is still Pending, an operator advanced THAT gate (<see cref="GateEntry.AdvanceRequestedAt"/>, set by
    /// POST /api/runs/{id}/gates/{gateId}/advance; H11b's next Pending write resets it) and the run records the directory
    /// ids the gate listed. A re-dispatch of H11b alone — a crash recovery, a resume, the advance of another gate — never
    /// approves (fail closed): the pass re-checks and gates again. Approved ids are kept for the rest of the run.
    /// </summary>
    private void ConsumeOtherTenantApproval(ProvisioningRun run)
    {
        if (!run.GateStates.TryGetValue(GuestExternalFlagGates.OtherTenantGuestsReview, out var gate)
            || gate.Status != GateState.Pending
            || gate.AdvanceRequestedAt is not { } advancedAt
            || run.InterStepState.ExternalFlagOtherTenantsUnderReview is not { Count: > 0 } underReview)
        {
            return;
        }
        var approved = run.InterStepState.ExternalFlagApprovedOtherTenantIds ??= new List<string>();
        var newlyApproved = new List<string>();
        foreach (var id in underReview)
        {
            if (!approved.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                approved.Add(id);
                newlyApproved.Add(id);
            }
        }
        run.InterStepState.ExternalFlagOtherTenantsUnderReview = null;
        gate.Status = GateState.Verified;
        gate.VerifiedAt = _timeProvider.GetUtcNow();
        gate.VerifierHandler = HandlerIdentifier;
        gate.Evidence = ToElement(new
        {
            outcome = "approved by the operator's advance of this gate",
            advanceRequestedAt = advancedAt,
            approvedNow = newlyApproved,
            approvedOtherTenantIds = approved.ToList(),
        });
        _logger.LogInformation("H11b other-directory review approved by advance: runId={RunId} directories={Count}",
            run.RunId, newlyApproved.Count);
    }

    /// <summary>The directories approved in this run (unparsable entries are ignored, so never approve anything).</summary>
    private static HashSet<Guid> ApprovedOtherTenants(ProvisioningRun run)
        => (run.InterStepState.ExternalFlagApprovedOtherTenantIds ?? [])
            .Select(id => Guid.TryParse(id, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .ToHashSet();

    /// <summary>One non-customer directory whose guests H11b would flag, by id, with its guest count (D15).</summary>
    private sealed record OtherTenantCount(string TenantId, int Guests);

    /// <summary>The other-directory review this pass stops at (stamp not proven fresh).</summary>
    private sealed record OtherTenantReview(IReadOnlyList<OtherTenantCount> Tenants, string NotFresh);

    /// <summary>Pending when the condition holds; an earlier Pending gate whose condition no longer holds is Verified.</summary>
    private static void SetReviewGate(ProvisioningRun run, string gateId, bool pending, JsonElement evidence, DateTimeOffset now)
    {
        if (pending)
        {
            run.GateStates[gateId] = new GateEntry { Status = GateState.Pending, VerifierHandler = HandlerIdentifier, Evidence = evidence };
        }
        else if (run.GateStates.TryGetValue(gateId, out var gate) && gate.Status == GateState.Pending)
        {
            gate.Status = GateState.Verified;
            gate.VerifiedAt = now;
            gate.VerifierHandler = HandlerIdentifier;
            gate.Evidence = evidence;
        }
    }

    private Task<HandlerResult> FailMissingAsync(ProvisioningRun run, string etag, string detail, CancellationToken ct)
        => FailAsync(run, etag, GuestExternalFlagRejectionCodes.MissingUpstreamState, $"{detail} Nothing was read or written.", null, ct);

    private async Task<HandlerResult> FailAsync(
        ProvisioningRun run,
        string etag,
        string rejectionCode,
        string diagnostic,
        object? evidence,
        CancellationToken cancellationToken)
    {
        run.MarkPhaseFailed(HandlerIdentifier, RunStatus.Failed, $"[{rejectionCode}] {diagnostic}");
        run.InterStepState.ExternalFlagCleanPass = false;
        run.RecordFailureGate($"h11b-{rejectionCode}", HandlerIdentifier, evidence is null ? null : ToElement(evidence));

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning("H11b failure state write LOST optimistic-concurrency race: runId={RunId} winningStatus={Status}",
                run.RunId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning("H11b failure state write raced with row delete: runId={RunId}", run.RunId);
        }

        return new HandlerResult.Failure(FailureClass.Resumable, rejectionCode, diagnostic);
    }

    private async Task<HandlerResult> CompleteAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        HandlerEnvelope envelope,
        bool clean,
        object evidence,
        CancellationToken cancellationToken,
        object? switchEvidence = null,
        bool switchChecksPassed = false)
    {
        var completedAt = _timeProvider.GetUtcNow();
        var element = ToElement(evidence);
        if (switchEvidence is not null)
        {
            var switchElement = ToElement(switchEvidence);
            // A gate is Verified only by its OWN check passing: the switch gates only when this pass ran field security
            // and the switch write or owner-go re-check and both passed (never on a Model 2 skip, which checked nothing).
            if (switchChecksPassed)
            {
                SetReviewGate(run, GuestExternalFlagGates.SwitchesOwnerGo, pending: false, switchElement, completedAt);
                SetReviewGate(run, GuestExternalFlagGates.AccessMarkerFieldSecurity, pending: false, switchElement, completedAt);
            }
            run.GateStates[GuestExternalFlagGates.ExternalAccessSwitchesState] = new GateEntry
            {
                Status = GateState.Verified,
                VerifiedAt = completedAt,
                VerifierHandler = HandlerIdentifier,
                Evidence = switchElement,
            };
        }
        run.MarkPhaseSucceeded(HandlerIdentifier, completedAt);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = completedAt - TimeSpan.FromMilliseconds(1),
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.ErrorDetail = null;
        run.InterStepState.ExternalFlagCleanPass = clean;
        if (clean)
        {
            // The guest review gates' own checks: a clean Model 1 pass classified every guest with nothing to review.
            SetReviewGate(run, GuestExternalFlagGates.GuestUnresolved, pending: false, element, completedAt);
            SetReviewGate(run, GuestExternalFlagGates.GuestSystemUserMissing, pending: false, element, completedAt);
            SetReviewGate(run, GuestExternalFlagGates.CustomerGuestFlaggedExternal, pending: false, element, completedAt);
            ClearOtherTenantReview(run, element, completedAt);
        }
        run.GateStates[GuestExternalFlagGates.ExternalFlag] = new GateEntry
        {
            Status = GateState.Verified,
            VerifiedAt = completedAt,
            VerifierHandler = HandlerIdentifier,
            Evidence = element,
        };

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H11b read and write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resume re-runs H11b, which re-reads every row.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, GuestExternalFlagRejectionCodes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H11b was in flight.");
        }
        return new HandlerResult.Success(idempotencyKey);
    }

    private static JsonElement ToElement(object evidence)
        => JsonDocument.Parse(JsonSerializer.Serialize(evidence)).RootElement.Clone();
}

/// <summary>
/// The clean-pass result of H11b, for the follow-on step that turns on the placement and team-share switches (P2-C):
/// those switches may be written only after a clean pass.
/// </summary>
public static class GuestExternalFlagCleanPass
{
    /// <summary>
    /// True only when H11b completed (in <see cref="ProvisioningRun.CompletedPhases"/>) AND recorded a clean Model 1 pass
    /// (<see cref="InterStepState.ExternalFlagCleanPass"/> = true). False for a Model 2 skip, a stop, or a run H11b has
    /// not completed. Fails closed: anything else is false.
    /// </summary>
    public static bool IsClean(ProvisioningRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.CompletedPhases.Any(p => string.Equals(p.Phase, HandlerIds.H11b, StringComparison.Ordinal))
            && run.InterStepState.ExternalFlagCleanPass == true;
    }
}
