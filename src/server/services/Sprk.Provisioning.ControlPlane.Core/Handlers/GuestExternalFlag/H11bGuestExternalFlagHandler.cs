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
//   2. The domain of internalemailaddress and the domain of the UPN must both exist and agree; the agreed domain is
//      resolved with Graph findTenantInformationByDomainName (the Worker's CrossTenantInformation.ReadBasic.All).
//      customer = a listed directory (never written); other = any other directory (sprk_isexternal = true, If-Match the
//      row's ETag, then read back); unresolved = anything else (never written; reviewed at the manual gate
//      h11b-guest-home-directory-unresolved unless a person already stored true, which is kept).
//   3. Refusals (the script's): customer directories absent, empty, malformed, holding the empty GUID or the stamp's own
//      directory; and guests to flag while no guest resolves to a customer directory. Graph 403 fails closed with a
//      remedy naming the missing role (the owner grants it — never L2).
//   4. Never clears a stored true. In Dataverse it writes nothing but sprk_isexternal = true.
//   5. P2-C, only after a clean Model 1 pass (ExternalAccessSwitchStep): on a PROVEN-fresh stamp whose access markers are
//      field-secured, turns on the three external-access switches (ExternalAccessSwitches.WrittenByL2) on the stamp
//      BFF's two slots through H4b's settings writer, then reads them back. A stamp not proven fresh stops at the manual
//      gate h11b-external-access-switches-owner-go; an unsecured or unreadable marker lock stops at
//      h11b-access-marker-field-security-unverified. Neither writes. ExternalAccess__FlaggedOfficeEdit__Enabled is never
//      written by L2 (held until #3861).
//
// CLEAN PASS: InterStepState.ExternalFlagCleanPass = true only when H11b completes a Model 1 pass with no unresolved
//   guest left for review, no missing systemuser and no refusal; false on a Model 2 skip and on every stop (a switch
//   gate included). Read it through GuestExternalFlagCleanPass.IsClean(run).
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
            return await RunPassAsync(run, etag, idempotencyKey, envelope, switchTarget, customerTenants, h11Guests, stopwatch,
                cancellationToken).ConfigureAwait(false);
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
        IReadOnlyList<ProvisionedUserRecord> h11Guests,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var tenantId = switchTarget.TenantId;
        var environmentUrl = switchTarget.EnvironmentUrl;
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

        // (5) Classify every guest.
        var domainCache = new Dictionary<string, DomainTenantOutcome>(StringComparer.Ordinal);
        var rows = new List<GuestRow>(guests.Count);
        foreach (var user in guests.Values.OrderBy(u => u.SystemUserId))
        {
            var check = GuestExternalFlagRules.CheckDomains(user);
            GuestClass guestClass;
            Guid? homeTenant = null;
            string reason;
            if (check.Domain is null)
            {
                guestClass = GuestClass.Unresolved;
                reason = check.UnresolvedReason!;
            }
            else
            {
                if (!domainCache.TryGetValue(check.Domain, out var outcome))
                {
                    outcome = await _resolver.ResolveAsync(check.Domain, tenantId, cancellationToken).ConfigureAwait(false);
                    domainCache[check.Domain] = outcome;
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
                    case DomainTenantOutcome.Resolved resolved when resolved.TenantId != Guid.Empty:
                        homeTenant = resolved.TenantId;
                        guestClass = GuestExternalFlagRules.ClassOf(resolved.TenantId, customerTenants);
                        reason = guestClass == GuestClass.Customer ? "home directory is a customer directory" : "home directory is not a customer directory";
                        break;
                    case DomainTenantOutcome.NotResolved notResolved:
                        guestClass = GuestClass.Unresolved;
                        reason = $"the email domain does not resolve to a directory: {notResolved.Reason}";
                        break;
                    default:
                        guestClass = GuestClass.Unresolved;
                        reason = "the email domain resolved to no directory id";
                        break;
                }
            }
            rows.Add(new GuestRow(user, guestClass, homeTenant, reason, GuestExternalFlagRules.ActionFor(guestClass, user.IsExternal)));
        }

        var toSet = rows.Where(r => r.Action == GuestAction.SetExternal).ToList();
        var customerCount = rows.Count(r => r.Class == GuestClass.Customer);

        // (6) The script's -Apply guard: guests to flag but none resolves to a customer directory — the list is likely wrong.
        if (toSet.Count > 0 && customerCount == 0)
        {
            return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.NoCustomerMatch,
                $"{toSet.Count} guest(s) would be flagged external, yet no guest belongs to the listed customer directories. " +
                "Check customerWorkforceTenantIds against the stamp BFF's WorkforceIdentity__CustomerTenantIds__N. Nothing was written.",
                Evidence(rows, missing, written: []), cancellationToken).ConfigureAwait(false);
        }

        // (7) Write sprk_isexternal = true on each outsider not yet flagged (If-Match the listed row), then read it back.
        var written = new List<Guid>();
        foreach (var row in toSet)
        {
            var user = row.User;
            if (string.IsNullOrWhiteSpace(user.ETag))
            {
                return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.WriteFailed,
                    $"Systemuser {user.SystemUserId:D} was listed without an ETag; H11b writes only If-Match the listed row.",
                    Evidence(rows, missing, written), cancellationToken).ConfigureAwait(false);
            }
            var write = await _store.SetExternalAsync(environmentUrl, tenantId, user.SystemUserId, user.ETag!, cancellationToken)
                .ConfigureAwait(false);
            switch (write)
            {
                case ExternalFlagWriteOutcome.PreconditionFailed conflict:
                    return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.WriteConflict,
                        $"Systemuser {user.SystemUserId:D} changed since it was listed (412) and was not overwritten: " +
                        $"{conflict.Diagnostic}. Resume re-lists and re-checks it.", Evidence(rows, missing, written), cancellationToken)
                        .ConfigureAwait(false);
                case ExternalFlagWriteOutcome.Failure failure:
                    return await FailAsync(run, etag, GuestExternalFlagRejectionCodes.WriteFailed,
                        $"Setting sprk_isexternal on systemuser {user.SystemUserId:D} failed: {failure.Diagnostic}.",
                        Evidence(rows, missing, written), cancellationToken).ConfigureAwait(false);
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
                    $"Systemuser {user.SystemUserId:D} was written but {detail}.", Evidence(rows, missing, written), cancellationToken)
                    .ConfigureAwait(false);
            }
            written.Add(user.SystemUserId);
        }

        var review = rows.Where(r => r.Action == GuestAction.ReviewUnresolved).ToList();
        var customerFlagged = rows.Count(r => r.Action == GuestAction.ReviewCustomerFlaggedExternal);
        if (customerFlagged > 0)
        {
            // Customer staff are internal on Model 1; H11b never clears a stored true — a person sets it back.
            _logger.LogWarning(
                "H11b: {Count} customer guest(s) are flagged external; H11b never clears the flag (a person reviews them): runId={RunId}",
                customerFlagged, envelope.RunId);
        }

        var evidence = Evidence(rows, missing, written);
        stopwatch.Stop();
        if (review.Count > 0 || missing.Count > 0)
        {
            _logger.LogWarning(
                "H11b stopped at a manual gate: runId={RunId} unresolved={Unresolved} missingSystemUsers={Missing} written={Written} durationMs={DurationMs}",
                envelope.RunId, review.Count, missing.Count, written.Count, stopwatch.ElapsedMilliseconds);
            return await GateAsync(run, etag, idempotencyKey, review.Count > 0, missing.Count > 0, evidence, cancellationToken)
                .ConfigureAwait(false);
        }

        _logger.LogInformation(
            "H11b guest external flag clean: runId={RunId} guests={Guests} written={Written} durationMs={DurationMs}",
            envelope.RunId, rows.Count, written.Count, stopwatch.ElapsedMilliseconds);

        // (8) P2-C: the flag pass is clean (check 1) — now the external-access switches (checks 2–3, write, read-back).
        var switches = await _switches.RunAsync(run, switchTarget, cancellationToken).ConfigureAwait(false);
        switch (switches)
        {
            case ExternalAccessSwitchOutcome.Gate gate:
                return await SwitchGateAsync(run, etag, idempotencyKey, gate, cancellationToken).ConfigureAwait(false);
            case ExternalAccessSwitchOutcome.Refused refusedSwitch:
                return await FailAsync(run, etag, refusedSwitch.RejectionCode, refusedSwitch.Diagnostic, null, cancellationToken)
                    .ConfigureAwait(false);
            case ExternalAccessSwitchOutcome.Written ws:
                return await CompleteAsync(run, etag, idempotencyKey, envelope, clean: true, evidence, cancellationToken, ws.Evidence)
                    .ConfigureAwait(false);
            case ExternalAccessSwitchOutcome.OwnerGoComplete done:
                return await CompleteAsync(run, etag, idempotencyKey, envelope, clean: true, evidence, cancellationToken, done.Evidence)
                    .ConfigureAwait(false);
            default:
                throw new System.Diagnostics.UnreachableException("ExternalAccessSwitchOutcome union changed — update H11b.");
        }
    }

    /// <summary>
    /// A P2-C switch gate: the flag pass was clean, but no switch is written. WaitingOnGate with <paramref name="gate"/>'s
    /// gate Pending (the other switch gate, if it was Pending, is Verified). Not a completion: advancing the gate re-runs H11b.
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
        SetReviewGate(run, GuestExternalFlagGates.SwitchesOwnerGo,
            string.Equals(gate.GateId, GuestExternalFlagGates.SwitchesOwnerGo, StringComparison.Ordinal), element, now);
        SetReviewGate(run, GuestExternalFlagGates.AccessMarkerFieldSecurity,
            string.Equals(gate.GateId, GuestExternalFlagGates.AccessMarkerFieldSecurity, StringComparison.Ordinal), element, now);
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

    /// <summary>The pass's evidence: counts and per-guest rows by id (never name, email or UPN — D15).</summary>
    private static object Evidence(IReadOnlyList<GuestRow> rows, IReadOnlyList<object> missing, IReadOnlyList<Guid> written) => new
    {
        guests = rows.Count,
        customer = rows.Count(r => r.Class == GuestClass.Customer),
        other = rows.Count(r => r.Class == GuestClass.Other),
        unresolved = rows.Count(r => r.Class == GuestClass.Unresolved),
        toReview = rows.Count(r => r.Action == GuestAction.ReviewUnresolved),
        customerFlaggedExternal = rows.Count(r => r.Action == GuestAction.ReviewCustomerFlaggedExternal),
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
        object evidence,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var element = ToElement(evidence);
        run.Status = RunStatus.WaitingOnGate;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = null;
        run.InterStepState.ExternalFlagCleanPass = false;
        SetReviewGate(run, GuestExternalFlagGates.GuestUnresolved, unresolved, element, now);
        SetReviewGate(run, GuestExternalFlagGates.GuestSystemUserMissing, missingSystemUsers, element, now);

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
        object? switchEvidence = null)
    {
        var completedAt = _timeProvider.GetUtcNow();
        var element = ToElement(evidence);
        if (switchEvidence is not null)
        {
            var switchElement = ToElement(switchEvidence);
            SetReviewGate(run, GuestExternalFlagGates.SwitchesOwnerGo, pending: false, switchElement, completedAt);
            SetReviewGate(run, GuestExternalFlagGates.AccessMarkerFieldSecurity, pending: false, switchElement, completedAt);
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
        SetReviewGate(run, GuestExternalFlagGates.GuestUnresolved, pending: false, element, completedAt);
        SetReviewGate(run, GuestExternalFlagGates.GuestSystemUserMissing, pending: false, element, completedAt);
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
