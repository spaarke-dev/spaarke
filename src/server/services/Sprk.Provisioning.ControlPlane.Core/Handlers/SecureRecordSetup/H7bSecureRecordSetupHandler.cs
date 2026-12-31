// -----------------------------------------------------------------------------
// H7bSecureRecordSetupHandler.cs
//
// L2 CONTROL-PLANE H7b — the per-environment Secure Record setup (T256; unified-access-control-r2 INCOMING-145,
// owner F10 = a: a control-plane handler step, not a hand-edited runbook).
//
// PURPOSE:
//   Every environment that may hold a secure project, matter or work assignment needs things NO solution import can
//   create (INCOMING-145 §1): the "Secure Record" business unit (no users, ever), its named memberless Owner team
//   "Secure Record Owners", the "Secure Record Owner" role created INSIDE that unit (a child-unit role cannot be
//   packaged — T218e — and its containment is the point, setup guide §5.2) holding exactly the Read-at-Basic set of
//   config/secure-record-owner-role.json, that role on the named team alone, the BFF-managed field-security
//   memberships (task 150), and the contact identity-binding field-security memberships (INCOMING-141 / task 141,
//   T255: "Spaarke Identity Link Readers" ← every default team, "Spaarke Identity Link Writers" ← the BFF's application
//   users only). Without them every BFF secure path refuses (sdap.provision.secure_owner_team_not_found), and the BFF
//   can neither read nor write a contact binding (the field-secured columns are hidden from it), so contact-bound
//   sign-ins (CIAM, Type-2) fail.
//   It also checks the environment can serve the BFF at all: sprk_noaccessentry (#1364) must be readable, or the BFF's
//   fail-closed deny-list reader denies every read.
//
//   The steps live in SecureRecordSetupProcedure (read-then-write, refusals before any write, verify at the end). This
//   class owns what every handler owns: the run row, its upstream guards, Level-3 idempotency, the dry run, the
//   §4C mapping and the Cosmos state write.
//
// CUSTOMER UNIT (T259, ISS-010 / owner 2026-10-09): H7b also checks INCOMING-145 §6 T1 (the customer's unit, H10's
//   InterStepState.CustomerBusinessUnitId, is a direct child of the root) and T3 (both BFF application users are in it),
//   refusing QuarantineRequired otherwise; S2 already refuses any user in the Secure Record unit.
//
// DAG: [H7b] = { H6 } (it reads the package's tables' metadata). H9 waits for it, so no BFF is deployed to an
// environment without sprk_noaccessentry or with NULL secure flags; H13 waits for it (INCOMING-145 §2).
//
// AUTH: the BFF app registration via the FR-39 chain — the identity H6/H7 use (no new secret, ADR-028 A4). The
//   options are H7's EnvVarValuesOptions (one identity, one configuration section).
//
// DRY RUN (intake secureRecordSetupDryRun = "true"): every read, zero writes, the plan in gate h7b-secure-setup-plan,
//   and the run stops here (Resumable secure_setup.dry_run) so nothing later runs against an environment the dry run
//   left unconfigured. To apply, start a run without the flag (every handler before H7b is idempotent).
//
// IDEMPOTENCY: Level 3 key secure-setup-{customerId}-{setHash}; setHash = SHA-256 over the procedure version and the
//   file's sorted privilege names (INCOMING-145 §2.3) — extending the codified set or changing the procedure re-applies.
//   A second run in a NEW run row re-executes every step, which then reads and writes nothing (pinned by tests).
//
// ROLLBACK CLASSIFICATION (§4C): Resumable everywhere except the owner-decision refusals listed in
//   SecureRecordSetupRejectionCodes (QuarantineRequired). No RetryableWithCleanup path: every write is guarded by a read,
//   so re-running after a mid-way failure resumes where it stopped. S31 (the product content owner team) keeps no such
//   record: a team or role it created and could not finish is refused on the next run (condition 4), as the script does.
//   S30: the ids of the External Collaborators unit and role this run created are kept in InterStepState (ExternalCollaboratorsCreatedUnitId / RoleId) on every exit, so a
//   resume finishes them instead of quarantining them as a wrong shape.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.EnvVarValues;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H7bSecureRecordSetupHandler : IProvisioningHandler
{
    /// <summary>Handler identifier.</summary>
    public const string HandlerIdentifier = HandlerIds.H7b;

    /// <summary>Non-secret parameter key carrying the Entra tenant id (§4D I1).</summary>
    public const string TenantIdParameterKey = "tenantId";

    /// <summary>Verified gate: the environment is in the codified Secure Record state.</summary>
    public const string SetupGateId = "h7b-secure-record-setup";

    /// <summary>Pending gate carrying a dry run's plan.</summary>
    public const string PlanGateId = "h7b-secure-setup-plan";

    /// <summary>
    /// Version of the procedure, part of the idempotency hash: a run that completed an older procedure does not
    /// short-circuit past a step added since.
    /// </summary>
    /// <remarks>
    /// 2 = T255: S15–S18, the contact identity-binding profiles' memberships (INCOMING-141).
    /// 3 = T259: §6 T1/T3 — the customer's business unit is a direct child of the root and holds both BFF application users.
    /// 4 = ISS-020 / #1565: S19–S21, the standing-grant profile (BFF application users as members) and the task-154 role split.
    /// 5 = ISS-025 / #1803: S22, the lock on contact.sprk_externalinvitedon and (once present) sprk_externalinvitecodehash.
    /// 6 = S23: the BFF's runtime application user holds "Spaarke Ontology Service"; no team or interactive user does.
    /// 7 = S24 (#2605): the ontology writer application user holds exactly "Spaarke Ontology Service" and is the only member
    ///     of the two ontology-writer profiles.
    /// 8 = task 267 (#2618): S24 — the writer is alone in its own unit "Spaarke Ontology Writer" and holds that unit's copy of
    ///     the role; S11/S16 skip that unit's default team; S25 — "Spaarke Basic User" on the customer unit's default team.
    /// 9 = task 268: S26 — the lock on the invoice amounts and firm (ebilling-r1 task 166, EB-D-200), verified only.
    /// 10 = task 270: S27 — the lock on the invoice family's core-record lookups and invoice links (unified-access-control-r2
    ///      #2799); S28 — the lock on the message-access columns (field-mapping task 054b); both verified only.
    /// 11 = S28 also verifies the three optional private-context columns where they exist (field-mapping 056b).
    /// 12 = S22 also verifies that auditing and Advanced Find are off on contact.sprk_externalinvitecodehash where it exists
    ///      (ISS-025 / #1803), verified only.
    /// 13 = S29 — the BFF's two application users hold "Spaarke Decision Record Reader" (DEF-059); the role's one privilege and
    ///      its holders are verified only, and only the user-to-role association is written.
    /// 14 = S28 requires all eight message-access columns and their lock: SpaarkeMaster 1.3.6.0 (#3729) creates and locks the
    ///      direct recipient and the three private-context references, so an absent one now refuses (was: noted, skipped).
    ///      CompletedPhases is per run, so a new run re-runs H7b whatever the version; the bump covers a redelivery of H7b's
    ///      queue message within the same run that recorded H7b complete under 13.
    /// 15 = S28 requires the ninth message-access column, the email-document filing retry marker
    ///      <c>sprk_communication.sprk_documentfilingpending</c> (spaarkeai-word-add-in-r1 task 154): SpaarkeMaster 1.3.7.0
    ///      creates and locks it, so an absent or unlocked marker refuses. A run that recorded H7b complete under 14 re-runs S28.
    /// 16 = #3780 (owner decision OQ-1 (a)): the External Collaborators unit's default team, where that unit exists, is left
    ///      out of S11/S16 and the verify demand and refused in any field-security profile at S24 (two units of the name
    ///      refuse). As for 15, the bump covers a redelivery of H7b's queue message within the same run that recorded H7b
    ///      complete under 15.
    /// 17 = S30 (owner decision 2026-12-08): H7b creates the External Collaborators unit, its default team and the
    ///      "Spaarke External Collaborator" role on every stamp from config/external-collaborator-role.json (only what is
    ///      missing; a wrong shape refuses at a manual gate). The definition's hash is part of the set hash, so a change to
    ///      the file re-runs H7b too.
    /// 18 = S31 (rules-engine-r1 Q-700-1, owner 2026-12-10): H7b creates the memberless "Spaarke Product Content Owners" team
    ///      and its "Product Content Owner" role in the ROOT unit from config/product-content-owner-role.json (only what is
    ///      missing; a wrong shape refuses; deferred, nothing written, where metadata lacks a declared table). The
    ///      definition's hash is part of the set hash.
    /// 19 = S24: the ontology writer is also the only member of "Spaarke Ontology Writer IP Right Writers"
    ///      (spaarke-ip-module-r1 DEF-40), which SpaarkeMaster ships first in 1.5.0.0. Until an environment
    ///      has that release, S24 refuses (Resumable, nothing written).
    /// 20 = S32 (spaarke-data-onboarding-r1 task 041): the memberships of the three monitoring-flag profiles; S24 allows the
    ///      ontology writer in "Spaarke Monitoring Flag Reader". The profiles ship in the first SpaarkeMaster release after
    ///      1.6.0.0. Until an environment has that release, S32 refuses (Resumable, nothing written).
    /// </remarks>
    internal const string ProcedureVersion = "secure-setup-procedure=20";

    private readonly IProvisioningRunRepository _repository;
    private readonly ISecureRecordSetupDataverse _dataverse;
    private readonly EnvVarValuesOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<H7bSecureRecordSetupHandler> _logger;
    private readonly Func<SecureRecordOwnerRoleSet> _roleSet;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    /// <summary>Constructs the handler (production: the embedded codified set).</summary>
    public H7bSecureRecordSetupHandler(
        IProvisioningRunRepository repository,
        ISecureRecordSetupDataverse dataverse,
        IOptions<EnvVarValuesOptions> options,
        TimeProvider timeProvider,
        ILogger<H7bSecureRecordSetupHandler> logger)
        : this(repository, dataverse, options, timeProvider, logger, () => SecureRecordOwnerRoleSet.Embedded)
    {
    }

    /// <summary>Test seam: the codified set comes from <paramref name="roleSet"/>.</summary>
    internal H7bSecureRecordSetupHandler(
        IProvisioningRunRepository repository,
        ISecureRecordSetupDataverse dataverse,
        IOptions<EnvVarValuesOptions> options,
        TimeProvider timeProvider,
        ILogger<H7bSecureRecordSetupHandler> logger,
        Func<SecureRecordOwnerRoleSet> roleSet)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(roleSet);
        _repository = repository;
        _dataverse = dataverse;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _roleSet = roleSet;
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
                $"H7bSecureRecordSetupHandler invoked with mismatched HandlerId '{envelope.HandlerId}' (expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("H7b Secure Record setup starting: runId={RunId} customerId={CustomerId}",
            envelope.RunId, envelope.CustomerId);

        // (1) The run row (§4D I3: the repository requires the partition key).
        var read = await _repository.ReadRunAsync(envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RunNotFound,
                $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }
        var run = read.Run;
        var etag = read.ETag;
        var parameters = run.Parameters.NonSecret;
        var state = run.InterStepState;

        // (2) Upstream guards — each fires before any Dataverse call.
        if (!parameters.TryGetValue(TenantIdParameterKey, out var tenantId) || string.IsNullOrWhiteSpace(tenantId))
        {
            return await FailMissingAsync(run, etag, "tenantId",
                "Run parameter 'tenantId' is required (§4D I1 — H7b never guesses the tenant).", cancellationToken).ConfigureAwait(false);
        }
        if (string.IsNullOrWhiteSpace(state.DataverseEnvUrl))
        {
            return await FailMissingAsync(run, etag, "dataverseEnvUrl",
                "InterStepState.dataverseEnvUrl is absent: H5 adopts the environment H7b configures.", cancellationToken).ConfigureAwait(false);
        }
        if (string.IsNullOrWhiteSpace(state.BffAppRegId))
        {
            return await FailMissingAsync(run, etag, "bffAppRegId",
                "InterStepState.bffAppRegId is absent: H3's BFF app registration is the identity H7b signs in as.", cancellationToken).ConfigureAwait(false);
        }
        if (!Guid.TryParse(state.BffAppRegSystemUserId, out var bffAppUser) || bffAppUser == Guid.Empty
            || !Guid.TryParse(state.SystemUserId, out var miAppUser) || miAppUser == Guid.Empty)
        {
            return await FailMissingAsync(run, etag, "bffAppRegSystemUserId/systemUserId",
                "InterStepState.bffAppRegSystemUserId and systemUserId (H10's two Dataverse application users) must both be GUIDs: " +
                "they are the only members of the BFF writer field-security profile (S12).", cancellationToken).ConfigureAwait(false);
        }
        if (!Guid.TryParse(state.CustomerBusinessUnitId, out var customerUnitId) || customerUnitId == Guid.Empty)
        {
            return await FailMissingAsync(run, etag, "customerBusinessUnitId",
                "InterStepState.customerBusinessUnitId (H10's customer business unit) must be a GUID: H7b checks it is a direct " +
                "child of the root and holds both BFF application users (INCOMING-145 §6 T1/T3).", cancellationToken).ConfigureAwait(false);
        }
        if (!SecureRecordSetupIntake.TryReadDryRun(parameters, out var dryRun))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, SecureRecordSetupRejectionCodes.DryRunInvalid,
                $"Run parameter '{IntakeParameterCatalog.SecureRecordSetupDryRun}' must be 'true' or 'false' (POST /api/runs " +
                "refuses anything else; this is defence in depth).", null, cancellationToken).ConfigureAwait(false);
        }
        if (_options.Credentials.ClientSecretIsRequiredFirst(EnvVarValuesOptions.SectionName)
            && string.IsNullOrWhiteSpace(_options.ClientSecret))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, SecureRecordSetupRejectionCodes.MissingClientSecret,
                "EnvVarValuesOptions:ClientSecret is empty and the FR-39 chain's primary is ClientSecret. H7b signs in exactly " +
                "as H7 does; secret-free Workers configure EnvVarValues:Credentials:Order:0=ManagedIdentityFederated. Nothing " +
                "was called.", null, cancellationToken).ConfigureAwait(false);
        }

        SecureRecordOwnerRoleSet roleSet;
        try
        {
            roleSet = _roleSet();
            _ = ExternalCollaboratorRoleDefinition.Embedded;   // S30: a missing or invalid definition fails here, before any call
            _ = ProductContentOwnerRoleDefinition.Embedded;    // S31: likewise
        }
        catch (InvalidOperationException ex)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, SecureRecordSetupRejectionCodes.RoleSetInvalid,
                ex.Message, null, cancellationToken).ConfigureAwait(false);
        }

        // (3) Level-3 idempotency.
        var setHash = ComputeSetHash(roleSet);
        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId, setHash);
        if (!dryRun && run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation("H7b idempotent no-op: runId={RunId} idempotencyKey={IdempotencyKey}", envelope.RunId, idempotencyKey);
            return new HandlerResult.Success(idempotencyKey);
        }

        // (4) The procedure. S24's writer (#2605): absent or unparseable is Guid.Empty, which the procedure refuses Resumable
        // ("start a new run"): a run whose H10 completed before task 266 has no writer. Its unit (task 267) likewise: a run
        // whose H10 completed before task 267 has none.
        var writerAppUser = Guid.TryParse(state.OntologyWriterSystemUserId, out var parsedWriter) ? parsedWriter : Guid.Empty;
        var writerUnit = Guid.TryParse(state.OntologyWriterBusinessUnitId, out var parsedWriterUnit) ? parsedWriterUnit : Guid.Empty;
        var request = new SecureRecordSetupRequest(
            new SecureRecordSetupTarget(state.DataverseEnvUrl!, tenantId, state.BffAppRegId!),
            roleSet,
            [bffAppUser, miAppUser],
            miAppUser,
            writerAppUser,
            customerUnitId,
            writerUnit,
            dryRun)
        {
            ApplicationIds = ApplicationIdsOf(
                (bffAppUser, state.BffAppRegId), (miAppUser, state.MiClientId), (writerAppUser, state.OntologyWriterClientId)),
            // S30: what this run already created (an earlier attempt that stopped part-way); copied back on every exit below.
            ExternalCollaboratorsCreated = new ExternalCollaboratorsRunRecord
            {
                CreatedUnitId = ParseCreatedId(state.ExternalCollaboratorsCreatedUnitId),
                CreatedRoleId = ParseCreatedId(state.ExternalCollaboratorsCreatedRoleId),
            },
        };
        SecureRecordSetupOutcome outcome;
        try
        {
            outcome = await new SecureRecordSetupProcedure(_dataverse, _logger).RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SecureRecordSetupDataverseException ex)
        {
            RecordExternalCollaboratorsCreated(run, request.ExternalCollaboratorsCreated);
            _logger.LogWarning(ex, "H7b Dataverse fault: runId={RunId} kind={Kind}", envelope.RunId, ex.Kind);
            var code = ex.Kind switch
            {
                SecureRecordSetupFaultKind.Auth => SecureRecordSetupRejectionCodes.DataverseAuthFailure,
                SecureRecordSetupFaultKind.RateLimited => SecureRecordSetupRejectionCodes.RateLimited,
                _ => SecureRecordSetupRejectionCodes.DataverseInvocationFailed,
            };
            return await FailAsync(run, etag, FailureClass.Resumable, code,
                $"{ex.Message} {ex.ResumeAdvice ?? "Every step reads before it writes — resuming re-runs H7b safely."}", null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RecordExternalCollaboratorsCreated(run, request.ExternalCollaboratorsCreated);
            _logger.LogError(ex, "H7b infrastructure fault: runId={RunId}", envelope.RunId);
            return await FailAsync(run, etag, FailureClass.Resumable, SecureRecordSetupRejectionCodes.DataverseInvocationFailed,
                $"Secure Record setup infrastructure error: {ex.GetType().Name}: {ex.Message}. " +
                $"{ex.Data[ProductContentOwnerTeamSetup.ResumeAdviceDataKey] as string ?? "Resuming re-runs H7b safely."}",
                null, cancellationToken).ConfigureAwait(false);
        }

        RecordExternalCollaboratorsCreated(run, request.ExternalCollaboratorsCreated);
        switch (outcome)
        {
            case SecureRecordSetupOutcome.Refused refused:
                return await FailAsync(run, etag, refused.Class, refused.RejectionCode, refused.Diagnostic,
                    new { setHash, dryRun, writesBeforeRefusal = refused.Actions }, cancellationToken).ConfigureAwait(false);

            case SecureRecordSetupOutcome.Planned planned:
                _logger.LogInformation("H7b dry run: runId={RunId} plannedWrites={Count}", envelope.RunId, planned.Actions.Count);
                return await FailAsync(run, etag, FailureClass.Resumable, SecureRecordSetupRejectionCodes.DryRunComplete,
                    $"Dry run: nothing was written. {planned.Actions.Count} write(s) planned — see gate '{PlanGateId}'. " +
                    $"Start a run without '{IntakeParameterCatalog.SecureRecordSetupDryRun}' to apply.",
                    new { setHash, plan = planned.Actions }, cancellationToken, gateId: PlanGateId).ConfigureAwait(false);

            case SecureRecordSetupOutcome.Applied applied:
                stopwatch.Stop();
                _logger.LogInformation(
                    "H7b Secure Record setup succeeded: runId={RunId} writes={Writes} durationMs={DurationMs}",
                    envelope.RunId, applied.Actions.Count, stopwatch.ElapsedMilliseconds);
                return await MarkCompleteAsync(run, etag, idempotencyKey, envelope, new
                {
                    setHash,
                    businessUnitId = applied.State.BusinessUnitId,
                    customerBusinessUnitId = customerUnitId,
                    ownerTeamId = applied.State.OwnerTeamId,
                    roleId = applied.State.RoleId,
                    privilegeCount = applied.State.PrivilegeCount,
                    lockedTables = applied.State.LockedTables,
                    productContentOwners = applied.State.ProductContentOwners is { } pco
                        ? new { status = pco.Status, teamId = pco.TeamId, roleId = pco.RoleId, roleCopies = pco.RoleCopies, privileges = pco.Privileges, detail = pco.Detail }
                        : null,
                    notes = applied.State.Notes ?? [],
                    writes = applied.Actions,
                }, cancellationToken).ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unknown Secure Record setup outcome {outcome.GetType().Name}.");
        }
    }

    /// <summary>S32: user id to application id, without the pairs the run does not hold (the procedure refuses a missing one).</summary>
    private static Dictionary<Guid, Guid> ApplicationIdsOf(params (Guid UserId, string? ApplicationId)[] pairs)
    {
        var known = new Dictionary<Guid, Guid>();
        foreach (var (userId, value) in pairs)
        {
            if (userId != Guid.Empty && Guid.TryParse(value, out var applicationId) && applicationId != Guid.Empty)
            {
                known[userId] = applicationId;
            }
        }
        return known;
    }

    /// <summary>A recorded created id (GUID "D"), or null when absent or not a non-empty GUID.</summary>
    private static Guid? ParseCreatedId(string? value)
        => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : null;

    /// <summary>S30: keeps the ids of the External Collaborators unit and role this run created, for a resume (never cleared).</summary>
    private static void RecordExternalCollaboratorsCreated(ProvisioningRun run, ExternalCollaboratorsRunRecord created)
    {
        if (created.CreatedUnitId is { } unitId)
        {
            run.InterStepState.ExternalCollaboratorsCreatedUnitId = unitId.ToString("D");
        }
        if (created.CreatedRoleId is { } roleId)
        {
            run.InterStepState.ExternalCollaboratorsCreatedRoleId = roleId.ToString("D");
        }
    }

    /// <summary><c>secure-setup-{customerId}-{setHash}</c> (INCOMING-145 §2.3).</summary>
    internal static string BuildIdempotencyKey(string customerId, string setHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(setHash);
        return $"secure-setup-{customerId}-{setHash}";
    }

    /// <summary>
    /// The set's hash, the External Collaborator definition's (S30) and the product content owner definition's (S31), salted
    /// with <see cref="ProcedureVersion"/>.
    /// </summary>
    internal static string ComputeSetHash(SecureRecordOwnerRoleSet roleSet)
    {
        ArgumentNullException.ThrowIfNull(roleSet);
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(ProcedureVersion + "\n" + roleSet.RoleName + "\n" + roleSet.BusinessUnitName + "\n" + roleSet.SetHash() +
                "\n" + ExternalCollaboratorRoleDefinition.Embedded.SetHash() +
                "\n" + ProductContentOwnerRoleDefinition.Embedded.SetHash()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private Task<HandlerResult> FailMissingAsync(ProvisioningRun run, string etag, string missing, string detail, CancellationToken ct)
        => FailAsync(run, etag, FailureClass.Resumable, SecureRecordSetupRejectionCodes.MissingUpstreamState,
            $"Missing required upstream value '{missing}'. {detail}", null, ct);

    private async Task<HandlerResult> FailAsync(
        ProvisioningRun run,
        string etag,
        FailureClass failureClass,
        string rejectionCode,
        string diagnostic,
        object? evidence,
        CancellationToken cancellationToken,
        string? gateId = null)
    {
        run.Status = failureClass == FailureClass.QuarantineRequired ? RunStatus.Quarantined : RunStatus.Failed;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = $"[{rejectionCode}] {diagnostic}";
        if (failureClass == FailureClass.QuarantineRequired)
        {
            run.Quarantine = new QuarantineInfo
            {
                State = QuarantineState.Quarantined,
                Reason = diagnostic,
                QuarantinedByHandler = HandlerIdentifier,
                QuarantinedAt = _timeProvider.GetUtcNow(),
            };
        }

        JsonElement? gateEvidence = evidence is null ? null : JsonDocument.Parse(JsonSerializer.Serialize(evidence)).RootElement.Clone();
        if (gateId is null)
        {
            // ISS-035: no named gate -> this is a failure marker, cleared when H7b later succeeds.
            run.RecordFailureGate($"h7b-{rejectionCode}", HandlerIdentifier, gateEvidence);
        }
        else
        {
            // A named gate (the plan-approval gate) is a real operator gate, never auto-cleared.
            run.GateStates[gateId] = new GateEntry
            {
                Status = GateState.Pending,
                VerifierHandler = HandlerIdentifier,
                Evidence = gateEvidence,
            };
        }

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning("H7b failure state write LOST optimistic-concurrency race: runId={RunId} winningStatus={Status}",
                run.RunId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning("H7b failure state write raced with row delete: runId={RunId}", run.RunId);
        }

        return new HandlerResult.Failure(failureClass, rejectionCode, diagnostic);
    }

    private async Task<HandlerResult> MarkCompleteAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        HandlerEnvelope envelope,
        object evidence,
        CancellationToken cancellationToken)
    {
        var completedAt = _timeProvider.GetUtcNow();
        run.MarkPhaseSucceeded(HandlerIdentifier);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = completedAt - TimeSpan.FromMilliseconds(1),
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.ErrorDetail = null;
        run.GateStates[SetupGateId] = new GateEntry
        {
            Status = GateState.Verified,
            VerifierHandler = HandlerIdentifier,
            VerifiedAt = completedAt,
            Evidence = JsonDocument.Parse(JsonSerializer.Serialize(evidence)).RootElement.Clone(),
        };

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning("H7b success state write LOST optimistic-concurrency race: runId={RunId} winningStatus={Status}",
                run.RunId, conflict.Current.Run.Status);
            return new HandlerResult.Failure(FailureClass.Resumable, SecureRecordSetupRejectionCodes.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H7b read and write. Winning status: " +
                $"{conflict.Current.Run.Status}. Resume re-runs H7b, which then reads and writes nothing.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(FailureClass.Resumable, SecureRecordSetupRejectionCodes.RunDeletedDuringWrite,
                $"ProvisioningRun '{run.RunId}' was deleted while H7b was in flight.");
        }

        return new HandlerResult.Success(idempotencyKey);
    }
}
