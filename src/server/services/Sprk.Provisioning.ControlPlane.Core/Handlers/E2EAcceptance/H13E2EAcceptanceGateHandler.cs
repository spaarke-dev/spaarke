// -----------------------------------------------------------------------------
// H13E2EAcceptanceGateHandler.cs
//
// L2 CONTROL-PLANE H13 E2E acceptance-gate handler (task 055, wave C4 Batch 4E).
// THE FINAL GATE. Sole authority for the Dataverse registry
// `sprk_dataverseenvironment.SetupStatus → Ready` transition.
//
// PURPOSE:
//   Asserts EFFECTS not intentions (R7 principle). Independently re-verifies
//   every prior handler's silent-fail post-condition + samples the runtime
//   §4D tenant-isolation invariants (I2–I5) + samples cost envelope. Registry
//   transition happens if-and-only-if ALL five gates green. On any failure →
//   Cosmos state = Quarantined per §4C.
//   Task 230a: the naming-conformance step (SC #17) DELETED — it linted Spaarke
//   repo files absent from the Worker publish; scripts/naming-conformance-check.ps1
//   runs once as a blocking CI step. I1 (no hardcoded tenant) likewise left the
//   runtime set — it is a build-time property owned by the I1 ArchTest.
//   Task 260 (ISS-014): H13 also asks the stamp BFF to run its secure-record
//   isolation census (POST /api/platform/secure-record-isolation-census, the
//   keyless proof's identity and role) and refuses Ready unless it answers
//   `isolated` — findings / inert / a failed call quarantine; no verdict is
//   Resumable.
//
// SPEC / DESIGN references:
//   - spec.md FR-18 (H13 acceptance criteria) + SC #5 (extended validate
//     script) + SC #6 (all 7 traps re-verified) + SC #14 (cost envelope) +
//     §4B (T1–T7 trap catalog; T7 added by task 238) + §4C (Quarantined
//     rollback) + §4D (I2–I5 runtime invariants) + §15 #14 (cost).
//   - design.md §4.1 H13 row (final gate, downstream of H14) + §4B (trap
//     catalog + owning-handler post-condition table) + §4D (5 invariants).
//   - .claude/adr/ADR-004: single IProvisioningHandler-shape impl registered
//     in L2 DI (Path A exception for L2 orchestration — see project spec.md
//     § ADR Tensions).
//   - .claude/adr/ADR-010: register in L2, NOT BFF.
//   - .claude/adr/ADR-036: reuse background-job infrastructure; 3-level
//     idempotency (Level 1 = SB MessageId dedup by reconciler; Level 3 =
//     ProvisioningRun.CompletedPhases scan in this handler).
//   - .claude/adr/ADR-044: registry env id + sample assertion GUIDs follow
//     canonicalization (bare lowercase — enforced upstream at repository
//     boundary).
//
// AGGREGATE-GATE PATTERN:
//   H13 fans out to 5 collaborator seams in a deterministic order + collects
//   every outcome BEFORE deciding pass/fail — the operator sees the full
//   picture on failure, not just the first observed failure. Each collaborator
//   is invoked once; short-circuit-fail on any hard failure is deliberately
//   AVOIDED (contrast with H0.5 / H1 quota probes which short-circuit) because
//   H13's job is a COMPREHENSIVE snapshot for operator diagnosis — see
//   design.md §4.1 H13 row "final acceptance snapshot".
//
// ROLLBACK CLASSIFICATION (§4C mapping — declared at code level):
//   ┌───────────────────────────────────────────────┬───────────────────────────┐
//   │ Failure mode                                  │ §4C class                 │
//   ├───────────────────────────────────────────────┼───────────────────────────┤
//   │ Missing tenantId/subscriptionId/buildId/      │ Resumable                 │
//   │ dataverseUrl/bffApiUrl (idempotency)          │ (external precondition)   │
//   │ Missing InterStepState resourceGroupName/     │ Resumable                 │
//   │ appServiceName/keyVaultName (H2a outputs)     │ (upstream H2a not done)   │
//   │ Run not found in Cosmos partition             │ Resumable                 │
//   │ Extended validate script domain failure       │ QuarantineRequired        │
//   │ (SC #5 sample-check failed — silent-fail      │ (a post-swap sample check │
//   │ actually manifested)                          │ observed a defect that   │
//   │                                               │ blocks handoff)          │
//   │ Extended validate script infra fault          │ Resumable                 │
//   │ (pwsh / script missing / timeout)             │                           │
//   │ ANY T1–T7 trap FAILED                         │ QuarantineRequired        │
//   │ (silent-fail actually manifested — SC #6)     │                           │
//   │ Trap verifier InfraFault                      │ Resumable                 │
//   │ (probe could not run — no verdict)            │                           │
//   │ ANY I2–I5 invariant FAILED                    │ QuarantineRequired        │
//   │ (§4D CATASTROPHIC severity — cross-tenant     │                           │
//   │ bleed risk)                                   │                           │
//   │ Invariant verifier InfraFault                 │ Resumable                 │
//   │ Cost drift > threshold AND CostDriftFailsRun  │ QuarantineRequired        │
//   │ Cost drift > threshold AND !CostDriftFailsRun │ (advisory-warn — Ready    │
//   │                                               │ still transitions if all │
//   │                                               │ else green; per POML     │
//   │                                               │ deviation note)          │
//   │ Cost query infra fault                        │ Resumable                 │
//   │ Registry transition PATCH failed              │ Resumable                 │
//   │ (Web API 4xx/5xx / ETag conflict)             │ (retry after operator    │
//   │                                               │ resolves)                │
//   │ Concurrent Cosmos writer conflict             │ Resumable                 │
//   │ Run row deleted mid-flight                    │ Resumable                 │
//   └───────────────────────────────────────────────┴───────────────────────────┘
//
// IDEMPOTENCY (per POML constraint):
//   Key = validate-{customerId}-{buildId} — buildId is the BFF CI build number
//   (deterministic per §4.1 preamble; parity with H9's bff-{customerId}-
//   {buildId}). Level-3 scan: run.CompletedPhases search for (Phase="H13",
//   IdempotencyKey==expected). Match ⇒ Success no-op BEFORE any collaborator
//   seam is invoked — a repeat/retry for the same build is a no-op; a NEW
//   build gets a NEW key + re-verifies from scratch.
//
// PLACEMENT JUSTIFICATION (CLAUDE.md §10):
//   H13 lives in L2 (not BFF) per spec §5.2 / D3 / D8 / D12; consumes NO
//   AI-internal types (ADR-013 forcing-function rule — no IActionResolver,
//   IActionRunner, IOpenAiClient, IPlaybookService injection). Uses
//   IProvisioningRunRepository (task 037) + 5 dedicated seams
//   (IE2EValidationRunner, IE2ETrapVerifier, IE2EInvariantVerifier,
//   ICostEnvelopeChecker, IRegistrySetupStatusUpdater);
//   no BFF-facade dependencies.
//
// COMPONENT JUSTIFICATION (CLAUDE.md §11):
//   Existing: scripts/Validate-DeployedEnvironment.ps1 (operator-invocable).
//     It does not extend the
//     automated per-run Cosmos state transition + registry-status transition
//     + §4C Quarantine semantics H13 needs.
//   Extension: no — H13 is the SOLE authoritative gate for Setup Status =
//     Ready. Extending Validate-DeployedEnvironment.ps1 alone cannot own
//     Cosmos state transitions + §4C Quarantined semantics + Dataverse
//     registry transition — those require an IProvisioningHandler.
//   Cost-of-doing-nothing: registry rows could transition to Ready with
//     silent trap failures still present (T1 keyVaultReferenceIdentity
//     mismatch → BFF boots with null KV refs → runtime failures the moment
//     the operator hands the env to the customer). H13 is the r1 acceptance
//     floor.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Contracts.Provisioning;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.SolutionImport;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Reconciler;
using Sprk.Provisioning.ControlPlane.Registry;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H13E2EAcceptanceGateHandler : IProvisioningHandler
{
    /// <summary>Handler identifier — matches design.md §4.1 catalog verbatim.</summary>
    public const string HandlerIdentifier = HandlerIds.H13;

    /// <summary>Non-secret parameter key carrying the Entra tenant id — every trap/invariant probe scopes to it.</summary>
    public const string TenantIdParameterKey = "tenantId";

    /// <summary>Non-secret parameter key carrying the customer subscription id (ADR-027 D4) — required for cost query + ARM trap probes.</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    // Not run parameters (tasks 245a / 245b, G25):
    //   - the customer resource group, BFF App Service and customer Key Vault → H2a outputs
    //     (InterStepState.ResourceGroupName / .AppServiceName / .KeyVaultName);
    //   - the deployed BFF URL and build → H9 outputs (InterStepState.BffApiUrl / .BffBuildId);
    //   - the SPE owner credential for T6 → SpeContainerOptions.ContainerTypeOwners, by the intake
    //     containerTypeId.

    private readonly IProvisioningRunRepository _repository;
    private readonly IE2EValidationRunner _validationRunner;
    private readonly IE2ETrapVerifier _trapVerifier;
    private readonly IE2EInvariantVerifier _invariantVerifier;
    private readonly IStampKeylessVerifier _keylessVerifier;
    private readonly ICostEnvelopeChecker _costChecker;
    private readonly IRegistrySetupStatusUpdater _registryUpdater;
    private readonly IDataverseEnvironmentRegistryClient _registryClient;
    private readonly ICustomerMailboxVerifier _mailboxVerifier;
    private readonly IGridConfigurationRowVerifier _gridRowVerifier;
    private readonly ICustomerOwnerTeamsVerifier _ownerTeamsVerifier;
    private readonly IPolicyConfigurationVerifier _policyVerifier;
    private readonly IAppServiceSettingsReader _settingsReader;
    private readonly H13AcceptanceOptions _options;
    private readonly ILogger<H13E2EAcceptanceGateHandler> _logger;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    public H13E2EAcceptanceGateHandler(
        IProvisioningRunRepository repository,
        IE2EValidationRunner validationRunner,
        IE2ETrapVerifier trapVerifier,
        IE2EInvariantVerifier invariantVerifier,
        IStampKeylessVerifier keylessVerifier,
        ICostEnvelopeChecker costChecker,
        IRegistrySetupStatusUpdater registryUpdater,
        IDataverseEnvironmentRegistryClient registryClient,
        ICustomerMailboxVerifier mailboxVerifier,
        IGridConfigurationRowVerifier gridRowVerifier,
        ICustomerOwnerTeamsVerifier ownerTeamsVerifier,
        IPolicyConfigurationVerifier policyVerifier,
        IAppServiceSettingsReader settingsReader,
        IOptions<H13AcceptanceOptions> options,
        ILogger<H13E2EAcceptanceGateHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(validationRunner);
        ArgumentNullException.ThrowIfNull(trapVerifier);
        ArgumentNullException.ThrowIfNull(invariantVerifier);
        ArgumentNullException.ThrowIfNull(keylessVerifier);
        ArgumentNullException.ThrowIfNull(costChecker);
        ArgumentNullException.ThrowIfNull(registryUpdater);
        ArgumentNullException.ThrowIfNull(registryClient);
        ArgumentNullException.ThrowIfNull(mailboxVerifier);
        ArgumentNullException.ThrowIfNull(gridRowVerifier);
        ArgumentNullException.ThrowIfNull(ownerTeamsVerifier);
        ArgumentNullException.ThrowIfNull(policyVerifier);
        ArgumentNullException.ThrowIfNull(settingsReader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _validationRunner = validationRunner;
        _trapVerifier = trapVerifier;
        _invariantVerifier = invariantVerifier;
        _keylessVerifier = keylessVerifier;
        _costChecker = costChecker;
        _registryUpdater = registryUpdater;
        _registryClient = registryClient;
        _mailboxVerifier = mailboxVerifier;
        _gridRowVerifier = gridRowVerifier;
        _ownerTeamsVerifier = ownerTeamsVerifier;
        _policyVerifier = policyVerifier;
        _settingsReader = settingsReader;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<HandlerResult> HandleAsync(
        HandlerEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.CustomerId);

        if (!string.Equals(envelope.HandlerId, HandlerIdentifier, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"H13E2EAcceptanceGateHandler invoked with mismatched HandlerId '{envelope.HandlerId}' " +
                $"(expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation(
            "H13 E2E acceptance-gate starting: runId={RunId} customerId={CustomerId}",
            envelope.RunId, envelope.CustomerId);

        // (1) Load the ProvisioningRun. §4D I3: partition-key predicate
        //     required by construction (repository shape enforces it).
        var read = await _repository.ReadRunAsync(
            envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            _logger.LogWarning(
                "H13 aborted — ProvisioningRun not found: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return new HandlerResult.Failure(
                FailureClass.Resumable, H13Rejections.RunNotFound,
                $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }

        var run = read.Run;
        var etag = read.ETag;
        var parameters = run.Parameters.NonSecret;

        // (2) Parameter guards — every field H13 needs must be non-empty
        //     BEFORE any collaborator seam is invoked (§4C Resumable).
        if (!TryGetNonEmpty(parameters, TenantIdParameterKey, out var tenantId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingTenantId,
                "Run parameter 'tenantId' is required by H13. " +
                "Every trap/invariant probe scopes to this tenant.",
                cancellationToken).ConfigureAwait(false);
        }
        if (!TryGetNonEmpty(parameters, SubscriptionIdParameterKey, out var subscriptionId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingSubscriptionId,
                "Run parameter 'subscriptionId' is required by H13 (ADR-027 D4 — cost query + ARM trap probes).",
                cancellationToken).ConfigureAwait(false);
        }
        // Task 245b: the deployed build and URL are H9's outputs (H13 ← H14 ← H9 in the DAG).
        var buildId = run.InterStepState.BffBuildId;
        if (string.IsNullOrWhiteSpace(buildId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingBuildId,
                "InterStepState.bffBuildId is not populated — H9 (BFF deploy) writes the build it deployed and must " +
                "complete before H13 (idempotency key: validate-{customerId}-{buildId}; registry sprk_bffversion).",
                cancellationToken).ConfigureAwait(false);
        }
        var bffApiUrl = run.InterStepState.BffApiUrl;
        if (string.IsNullOrWhiteSpace(bffApiUrl))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingBffApiUrl,
                "InterStepState.bffApiUrl is not populated — H9 (BFF deploy) writes the production URL it health-probed " +
                "and must complete before H13 (BFF sample /healthz + E2E round-trip target).",
                cancellationToken).ConfigureAwait(false);
        }

        var dataverseUrl = run.InterStepState.DataverseEnvUrl ?? string.Empty;
        if (string.IsNullOrWhiteSpace(dataverseUrl))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingDataverseEnvUrl,
                "InterStepState.dataverseEnvUrl is not populated — H5/H6 must complete before H13. " +
                "The extended validate script requires it for sample checks.",
                cancellationToken).ConfigureAwait(false);
        }

        // Customer stamp names — H2a outputs, read from InterStepState (task 245a,
        // G25), never from run parameters. REQUIRED: a blank value used to reach
        // the T1/T5/T7 ARM trap probes and the cost query as "" and surface as an
        // InfraFault that did not say H2a's output was missing.
        var resourceGroupName = run.InterStepState.ResourceGroupName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(resourceGroupName))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingResourceGroupName,
                "InterStepState.resourceGroupName is not populated — H2a (Bicep infra deploy) produces it and must " +
                "complete before H13. The cost-envelope query and the T1/T5/T7 ARM trap probes are scoped to it.",
                cancellationToken).ConfigureAwait(false);
        }
        var appServiceName = run.InterStepState.AppServiceName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(appServiceName))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingAppServiceName,
                "InterStepState.appServiceName is not populated — H2a (Bicep infra deploy) produces it and must " +
                "complete before H13. The T1/T5/T7 ARM trap probes inspect this App Service.",
                cancellationToken).ConfigureAwait(false);
        }
        var keyVaultName = run.InterStepState.KeyVaultName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(keyVaultName))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingKeyVaultName,
                "InterStepState.keyVaultName (the CUSTOMER Key Vault) is not populated — H2a (Bicep infra deploy) " +
                "produces it and must complete before H13. The T5 trap probe checks slot-MI RBAC on this vault.",
                cancellationToken).ConfigureAwait(false);
        }

        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId, buildId);

        // (3) Level-3 idempotency: durable no-op on duplicate.
        //     Per POML acceptance criterion 8: "no re-verification if
        //     idempotency-key matches AND registry status is Ready."
        if (run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            if (_options.HonorRegistryStatusReadyShortCircuit)
            {
                var snap = await _registryClient
                    .LookupByTenantIdAsync(tenantId, cancellationToken).ConfigureAwait(false);
                if (snap is not null && string.Equals(snap.SetupStatus, "Ready", StringComparison.Ordinal))
                {
                    _logger.LogInformation(
                        "H13 idempotent no-op (registry Ready): runId={RunId} idempotencyKey={IdempotencyKey}",
                        envelope.RunId, idempotencyKey);
                    return new HandlerResult.Success(idempotencyKey);
                }
                _logger.LogInformation(
                    "H13 idempotent no-op (level-3 CompletedPhases hit): runId={RunId} idempotencyKey={IdempotencyKey}",
                    envelope.RunId, idempotencyKey);
            }
            else
            {
                _logger.LogInformation(
                    "H13 idempotent no-op (level-3 CompletedPhases hit): runId={RunId} idempotencyKey={IdempotencyKey}",
                    envelope.RunId, idempotencyKey);
            }
            return new HandlerResult.Success(idempotencyKey);
        }

        // P3 review D2: every handler H13 depends on must have completed (a skip records a CompletedPhase as well). A resume
        // re-dispatches H13 without the DAG's readiness check, so a run that failed at H13 before a deploy added a
        // dependency (H9b, H11c, H11b, H7c) would otherwise complete without it. Checked after the idempotency short-circuit,
        // so a completed run stays a no-op.
        var completedPhases = run.CompletedPhases.Select(cp => cp.Phase).ToHashSet(StringComparer.Ordinal);
        var missingDependencies = DagAdvancer.HandlerDependencies[HandlerIdentifier]
            .Where(dependency => !completedPhases.Contains(dependency))
            .ToList();
        if (missingDependencies.Count > 0)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.DependenciesIncomplete,
                $"H13 needs {string.Join(", ", missingDependencies)} to complete first; the run has no CompletedPhase for " +
                "them, so acceptance did not run. Resuming re-dispatches H13 alone (not the missing handler), so it is refused " +
                "again: cancel this run and start a new (upgrade) run, whose DAG runs the missing handler(s) before H13.",
                cancellationToken).ConfigureAwait(false);
        }

        // Task 230b: H3's output — the keyless proof's token audience (api://{bffAppRegId}). Checked after the
        // idempotency short-circuit, so a completed run stays a no-op.
        var bffAppRegId = run.InterStepState.BffAppRegId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(bffAppRegId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.MissingBffAppRegId,
                "InterStepState.bffAppRegId is not populated — H3 (BFF app registration) produces it and must complete " +
                "before H13. The keyless proof's token is requested for api://{bffAppRegId}.",
                cancellationToken).ConfigureAwait(false);
        }
        var uamiClientId = run.InterStepState.MiClientId ?? string.Empty;
        // auth-v4 §10.4 (task 205d / punch row A41) — the UAMI principalId,
        // threaded through so the T2 probe can byte-compare it against the
        // observed azureactivedirectoryobjectid rather than trusting a
        // count=1 row alone.
        var uamiObjectId = run.InterStepState.MiObjectId ?? string.Empty;
        var aiSearchEndpoint = run.InterStepState.AiSearchEndpoint ?? string.Empty;
        var cosmosEndpoint = run.InterStepState.CosmosEndpoint ?? string.Empty;

        // (4) Live checks against the deployed BFF (SC #5): /healthz, /ping, CORS and the keyless proof (task 230b).
        E2EValidationOutcome validationOutcome;
        try
        {
            validationOutcome = await _validationRunner.RunAsync(
                new E2EValidationRequest(
                    CustomerId: envelope.CustomerId,
                    RunId: envelope.RunId,
                    DataverseUrl: dataverseUrl,
                    BffApiUrl: bffApiUrl,
                    TargetSlotName: _options.TargetSlotName,
                    BffAppRegId: bffAppRegId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H13 extended-validation infra fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.ExtendedValidationInfraFault,
                $"The live-check runner threw: {ex.GetType().Name}: {ex.Message}. Resume once the cause is cleared.",
                cancellationToken).ConfigureAwait(false);
        }

        // (5) Trap verifier (SC #6 — all 7 traps).
        TrapCatalogVerificationResult trapResult;
        try
        {
            trapResult = await _trapVerifier.VerifyAllAsync(
                new TrapVerificationRequest(
                    CustomerId: envelope.CustomerId,
                    RunId: envelope.RunId,
                    TenantId: tenantId,
                    SubscriptionId: subscriptionId,
                    DataverseUrl: dataverseUrl,
                    BffAppRegId: bffAppRegId,
                    UamiClientId: uamiClientId,
                    KeyVaultName: keyVaultName,
                    AppServiceName: appServiceName,
                    ResourceGroupName: resourceGroupName,
                    UamiObjectId: uamiObjectId,
                    // T6 selects the SPE owning-app credential by the run's container type (task 245b).
                    ContainerTypeId: parameters.TryGetValue(IntakeParameterCatalog.ContainerTypeId, out var containerTypeId)
                        ? containerTypeId?.Trim() ?? string.Empty
                        : string.Empty,
                    // T6 looks for H8's container in the owning app's app-only listing (task 248).
                    SpeContainerId: run.InterStepState.SpeContainerId?.Trim() ?? string.Empty,
                    // T4 checks the stamp identity's Exchange roles are limited to this group (task 251).
                    ExchangeScopeGroupId: parameters.TryGetValue(IntakeParameterCatalog.ExchangePolicyScopeGroupId, out var scopeGroupId)
                        ? scopeGroupId?.Trim() ?? string.Empty
                        : string.Empty,
                    // T7 checks both slots carry exactly the run's workforce tenant list (task 255, INCOMING-141).
                    // POST /api/runs stored it canonical and H4b re-validated it before writing; absent → T7 Failed.
                    CustomerWorkforceTenantIds: Sprk.Provisioning.ControlPlane.Core.Models.CustomerWorkforceTenantsRule.ParseStored(
                        parameters.TryGetValue(IntakeParameterCatalog.CustomerWorkforceTenantIds, out var workforceTenants)
                            ? workforceTenants
                            : null),
                    TenancyModel: run.TenancyModel ?? string.Empty,
                    // T7 checks both slots carry ExternalAccess__CustomerBusinessUnitId == H10's customer unit (task 265, #2265).
                    // Blank here is not an H13 rejection: T7 reports it as Failed (the run carries no H10 customer business unit).
                    CustomerBusinessUnitId: run.InterStepState.CustomerBusinessUnitId?.Trim() ?? string.Empty,
                    // T7 checks both slots carry Ontology__Writer__ManagedIdentityClientId == H2a's writer identity, and T3 that
                    // the writer holds no Graph app role (task 266, #2605). Blank is not an H13 rejection: T7 / T3 report it Failed.
                    OntologyWriterClientId: run.InterStepState.OntologyWriterClientId?.Trim() ?? string.Empty,
                    OntologyWriterObjectId: run.InterStepState.OntologyWriterObjectId?.Trim() ?? string.Empty),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H13 trap-verifier infra fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.TrapVerifierInfraFault,
                $"Trap verifier infra fault: {ex.GetType().Name}: {ex.Message}.",
                cancellationToken).ConfigureAwait(false);
        }
        _logger.LogInformation("H13 trap-catalog: runId={RunId} summary={Summary}",
            envelope.RunId, trapResult.ToLogSummary());

        // (6) Invariant verifier (§4D I2–I5; task 230a: I1 is build-time — the I1 ArchTest).
        InvariantCatalogVerificationResult invariantResult;
        try
        {
            invariantResult = await _invariantVerifier.VerifyAllAsync(
                new InvariantVerificationRequest(
                    CustomerId: envelope.CustomerId,
                    RunId: envelope.RunId,
                    TenantId: tenantId,
                    SubscriptionId: subscriptionId,
                    AiSearchEndpoint: aiSearchEndpoint,
                    CosmosEndpoint: cosmosEndpoint,
                    BffApiUrl: bffApiUrl,
                    // T227c: I4 checks the BFF is configured with this run's container type and H8's container.
                    ContainerTypeId: parameters.TryGetValue(IntakeParameterCatalog.ContainerTypeId, out var i4ContainerTypeId)
                        ? i4ContainerTypeId?.Trim() ?? string.Empty
                        : string.Empty,
                    SpeContainerId: run.InterStepState.SpeContainerId?.Trim() ?? string.Empty),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H13 invariant-verifier infra fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.InvariantVerifierInfraFault,
                $"Invariant verifier infra fault: {ex.GetType().Name}: {ex.Message}.",
                cancellationToken).ConfigureAwait(false);
        }
        _logger.LogInformation("H13 invariant-catalog: runId={RunId} summary={Summary}",
            envelope.RunId, invariantResult.ToLogSummary());

        // Task 230a: the naming-conformance step (SC #17) DELETED — a repo lint, now a blocking CI step.

        // (6b) Keyless stamp (task 230b, owner D13): ARM shows key auth off on every keyed resource and no key
        //      setting on any slot. The runtime half is the keyless proof inside step (4).
        StampKeylessOutcome keylessOutcome;
        try
        {
            keylessOutcome = await _keylessVerifier.VerifyAsync(
                new StampKeylessRequest(
                    CustomerId: envelope.CustomerId,
                    RunId: envelope.RunId,
                    SubscriptionId: subscriptionId,
                    ResourceGroupName: resourceGroupName,
                    AppServiceName: appServiceName),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            keylessOutcome = new StampKeylessOutcome.InfraFault($"{ex.GetType().Name}: {ex.Message}");
        }

        // (7) Cost envelope (SC #14 + §15 #14).
        // Task 223 (D-12): parse tenancyModel at the handler edge (matches H1's pattern) —
        // pre-D-12 the ArmCostEnvelopeChecker had an `_`-arm fallback that silently used
        // Model1SharedFloorEnvelopeUsd for any unrecognized string. That option + fallback are
        // deleted; since task 229 the checker expects one DedicatedStampEnvelopeUsd for every
        // model and uses the typed value only in its log line and summary.
        // Two distinct diagnostic channels below: costInfraDiag → CostQueryInfraFault (infra
        // fault from ARM); costTenancyDiag → InvalidTenancyModel (unparseable tenancyModel
        // at the H13 edge). Split rejection codes so operators pattern-matching on
        // `h13-invalid-tenancy-model` can find it in `run.ErrorDetail` directly.
        CostEnvelopeReport? costReport = null;
        string? costInfraDiag = null;
        string? costTenancyDiag = null;
        if (!Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.TryParse(run.TenancyModel, out var parsedTenancyModel))
        {
            costTenancyDiag =
                $"ProvisioningRun.tenancyModel '{run.TenancyModel ?? "(null)"}' is not a recognized TenancyModel. " +
                $"Expected: {Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.FormatExpectedValues()}. " +
                "Cost-envelope check could not run without a typed tenancy value (upstream RunsEndpoints " +
                "ValidateTenancyProfilePair normally 400s this at intake; H13 is the belt-and-braces defense).";
            _logger.LogWarning(
                "H13 cost-envelope: tenancyModel unparseable — cost check skipped: runId={RunId} tenancyModel={TenancyModel}",
                envelope.RunId, run.TenancyModel);
        }
        else
        {
            try
            {
                costReport = await _costChecker.CheckAsync(
                    new CostEnvelopeRequest(
                        CustomerId: envelope.CustomerId,
                        RunId: envelope.RunId,
                        SubscriptionId: subscriptionId,
                        TenancyModel: parsedTenancyModel,
                        ResourceGroupName: resourceGroupName,
                        DriftAdvisoryThreshold: _options.CostDriftAdvisoryThreshold),
                    cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("H13 cost-envelope: runId={RunId} summary={Summary}",
                    envelope.RunId, costReport.Summary);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex,
                    "H13 cost-query infra fault: runId={RunId} customerId={CustomerId}",
                    envelope.RunId, envelope.CustomerId);
                costInfraDiag = $"Cost query infra fault: {ex.GetType().Name}: {ex.Message}";
            }
        }

        // (7b) Secure-record isolation census (task 260, ISS-014): the stamp BFF runs the census its 15-minute job runs
        //      (same keyless-proof identity and role). After H11 (H13 <- H14 <- H12c <- H12a/b <- H11), so every guest
        //      already sits in its unit. Only `isolated` passes. It grades the TOPOLOGY (role depth, users in the Secure
        //      Record unit, owner team and role), not records, so a fresh stamp with no secure record yet is still graded;
        //      `inert` means the BFF finds no Secure Record unit at all — H7b creates it before H13 — so nothing was
        //      proved and the run quarantines.
        var censusRequest = new E2EValidationRequest(
            CustomerId: envelope.CustomerId,
            RunId: envelope.RunId,
            DataverseUrl: dataverseUrl,
            BffApiUrl: bffApiUrl,
            TargetSlotName: _options.TargetSlotName,
            BffAppRegId: bffAppRegId);
        SecureIsolationCensusOutcome censusOutcome;
        try
        {
            censusOutcome = await _validationRunner.RunSecureIsolationCensusAsync(censusRequest, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H13 secure-isolation census infra fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            censusOutcome = new SecureIsolationCensusOutcome.Inconclusive(
                $"The census call threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7c) Customer mailbox (task 263, #1562): the shared mailbox H14m created is in the scope group, Exchange
        //      authorizes the stamp identity's mail roles on it, and the stamp has exactly one verified account row.
        //      Read-only. Failed -> QuarantineRequired; no verdict -> Resumable.
        CustomerMailboxVerificationOutcome mailboxOutcome;
        try
        {
            mailboxOutcome = await _mailboxVerifier.VerifyAsync(
                new CustomerMailboxVerificationRequest(
                    CustomerId: envelope.CustomerId,
                    RunId: envelope.RunId,
                    TenantId: tenantId,
                    UamiClientId: uamiClientId,
                    ScopeGroupId: parameters.TryGetValue(IntakeParameterCatalog.ExchangePolicyScopeGroupId, out var mailboxScopeGroup) ? mailboxScopeGroup : string.Empty,
                    DisplayName: parameters.TryGetValue(IntakeParameterCatalog.DisplayName, out var mailboxDisplayName) ? mailboxDisplayName : string.Empty,
                    MailboxAddress: parameters.TryGetValue(IntakeParameterCatalog.CommunicationDefaultMailbox, out var mailboxAddress) ? mailboxAddress : string.Empty,
                    DataverseUrl: dataverseUrl,
                    BffAppRegId: bffAppRegId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 customer mailbox check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            mailboxOutcome = new CustomerMailboxVerificationOutcome.Inconclusive($"The customer mailbox check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7d) Ontology worklist row (ISS-050, #3379): H12b's worklist scope created it; it must still be present, active and
        //      in sync with config/worklist.gridconfiguration.json, or the Console Worklist answers 503 for every user.
        //      Read-only. Failed -> QuarantineRequired; no verdict -> Resumable.
        GridConfigurationRowOutcome worklistOutcome;
        try
        {
            worklistOutcome = await _gridRowVerifier.VerifyAsync(
                new GridConfigurationRowRequest(envelope.CustomerId, envelope.RunId, tenantId, dataverseUrl),
                () => WorklistGridConfiguration.Embedded,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 worklist row check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            worklistOutcome = new GridConfigurationRowOutcome.Inconclusive($"The worklist row check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7e) Customer owner teams (#2429): the two memberless Owner teams H7c set up in the customer's top unit are in the
        //      declared state (scripts/Set-CustomerOwnerTeams.ps1 -Verify, through H7c's procedure), and so are the Direct message
        //      unit, team and role and, on both slots, the two BFF settings that name them (H9). Read-only.
        //      Failed -> QuarantineRequired; no verdict -> Resumable.
        CustomerOwnerTeamsVerificationOutcome ownerTeamsOutcome;
        try
        {
            ownerTeamsOutcome = await _ownerTeamsVerifier.VerifyAsync(
                new CustomerOwnerTeamsVerificationRequest(
                    TenantId: tenantId,
                    DataverseUrl: dataverseUrl,
                    BffAppRegId: bffAppRegId,
                    CustomerBusinessUnitId: run.InterStepState.CustomerBusinessUnitId ?? string.Empty,
                    SubscriptionId: subscriptionId,
                    ResourceGroupName: resourceGroupName,
                    AppServiceName: appServiceName,
                    OntologyWriterBusinessUnitId: run.InterStepState.OntologyWriterBusinessUnitId ?? string.Empty),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 customer owner teams check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            ownerTeamsOutcome = new CustomerOwnerTeamsVerificationOutcome.Inconclusive($"The customer owner teams check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7f) Ontology policies (#2300): the policies and versions H12b seeded (do-lane, know-promotion, intake-approval) are
        //      still present and in sync with their definitions (sprk_enabled and the owner are not judged; a policy an
        //      administrator retired or published a version of through the product is left alone), or the nightly evaluator has no
        //      rules and the Decide and Do lanes stay empty. Read-only.
        //      Failed -> QuarantineRequired; no verdict -> Resumable.
        PolicyConfigurationOutcome policyOutcome;
        try
        {
            policyOutcome = await _policyVerifier.VerifyAsync(
                new PolicyConfigurationRequest(envelope.CustomerId, envelope.RunId, tenantId, dataverseUrl),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 policy check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            policyOutcome = new PolicyConfigurationOutcome.Inconclusive($"The policy check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7k) An upgrade keeps the existing app settings (#4645): production still holds every name H2a first read in this run,
        //      except in the lists H4b wrote whole. Names only; read-only. Nothing recorded = not checked, and the
        //      gate says so (PrepareRunStateForCompletion); the run still completes.
        //      Missing -> QuarantineRequired; no verdict -> Resumable.
        IReadOnlyList<string> settingsMissing = [];
        string? settingsUnreadable = null;
        if (run.InterStepState.ProductionAppSettingNames is { Count: > 0 })
        {
            try
            {
                var settings = await _settingsReader.ReadAsync(
                    new AppServiceSettingsReadRequest(subscriptionId, resourceGroupName, appServiceName, Names: null),
                    cancellationToken).ConfigureAwait(false);
                if (settings is AppServiceSettingsReadResult.Read readBack
                    && readBack.Slots.TryGetValue(ArmAppServiceSettingsWriter.ProductionSlotName, out var held))
                {
                    settingsMissing = KeptAppSettings.Missing(
                        run.InterStepState.ProductionAppSettingNames, held.Keys, run.InterStepState.RewrittenAppSettingLists);
                }
                else
                {
                    settingsUnreadable = (settings as AppServiceSettingsReadResult.Failure)?.Diagnostic ?? "no result for production";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                settingsUnreadable = SettingsCallFault.Of(ex);
                _logger.LogError("H13 app settings check infra fault: runId={RunId} customerId={CustomerId} fault={Fault}",
                    envelope.RunId, envelope.CustomerId, settingsUnreadable);
            }
        }

        // (7g) External record Documents row (#3426, D-51): H12b's external-record-documents scope created it; it must still be
        //      present, active and in sync with config/external-record-documents.gridconfiguration.json, or every external
        //      record's Documents section shows a load error. Same verifier as (7d), called with this row's definition.
        //      Read-only. Failed -> QuarantineRequired; no verdict -> Resumable.
        GridConfigurationRowOutcome externalDocumentsOutcome;
        try
        {
            externalDocumentsOutcome = await _gridRowVerifier.VerifyAsync(
                new GridConfigurationRowRequest(envelope.CustomerId, envelope.RunId, tenantId, dataverseUrl),
                () => ExternalRecordDocumentsGridConfiguration.Embedded,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 external record documents row check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            externalDocumentsOutcome = new GridConfigurationRowOutcome.Inconclusive($"The external record documents row check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7h) External record Invoices row (#2960, D-25): H12b's external-record-invoices scope created it; it must still be
        //      present, active and in sync with config/external-record-invoices.gridconfiguration.json, or the Invoices
        //      section of a Project or Matter shows a load error. Same verifier as (7d) and (7g), called with this row's definition.
        //      Read-only. Failed -> QuarantineRequired; no verdict -> Resumable.
        GridConfigurationRowOutcome externalInvoicesOutcome;
        try
        {
            externalInvoicesOutcome = await _gridRowVerifier.VerifyAsync(
                new GridConfigurationRowRequest(envelope.CustomerId, envelope.RunId, tenantId, dataverseUrl),
                () => ExternalRecordInvoicesGridConfiguration.Embedded,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 external record invoices row check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            externalInvoicesOutcome = new GridConfigurationRowOutcome.Inconclusive($"The external record invoices row check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7i) External record Events row (#2960, D-25): H12b's external-record-events scope created it; it must still be
        //      present, active and in sync with config/external-record-events.gridconfiguration.json, or the Events section of a Project, Matter or Work Assignment
        //      shows a load error. Same verifier as (7d), (7g) and (7h), called with this row's definition. Read-only.
        //      Failed -> QuarantineRequired; no verdict -> Resumable.
        GridConfigurationRowOutcome externalEventsOutcome;
        try
        {
            externalEventsOutcome = await _gridRowVerifier.VerifyAsync(
                new GridConfigurationRowRequest(envelope.CustomerId, envelope.RunId, tenantId, dataverseUrl),
                () => ExternalRecordEventsGridConfiguration.Embedded,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 external record events row check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            externalEventsOutcome = new GridConfigurationRowOutcome.Inconclusive($"The external record events row check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (7j) Invoice Files row (#2960, D-25): H12b's external-invoice-files scope created it; it must still be
        //      present, active and in sync with config/external-invoice-files.gridconfiguration.json, or the Files section of an Invoice
        //      shows a load error. Same verifier as (7d), (7g) and (7h), called with this row's definition. Read-only.
        //      Failed -> QuarantineRequired; no verdict -> Resumable.
        GridConfigurationRowOutcome externalFilesOutcome;
        try
        {
            externalFilesOutcome = await _gridRowVerifier.VerifyAsync(
                new GridConfigurationRowRequest(envelope.CustomerId, envelope.RunId, tenantId, dataverseUrl),
                () => ExternalInvoiceFilesGridConfiguration.Embedded,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "H13 external invoice files row check infra fault: runId={RunId} customerId={CustomerId}", envelope.RunId, envelope.CustomerId);
            externalFilesOutcome = new GridConfigurationRowOutcome.Inconclusive($"The external invoice files row check threw: {ex.GetType().Name}: {ex.Message}.");
        }

        // (8) DECISION: aggregate every collaborator's outcome + pick failure
        //     with correct §4C classification. Priority order:
        //       (a) Trap/invariant FAILED → QuarantineRequired (silent-fail
        //           actually manifested — CATASTROPHIC).
        //       (a1) Secure-isolation census not isolated / inert / failed → QuarantineRequired (task 260).
        //       (a2) Stamp accepts keys (ARM, task 230b) → QuarantineRequired.
        //       (a3) Customer mailbox missing / foreign / unverified (task 263) → QuarantineRequired.
        //       (a4) Worklist row absent / inactive / drifting (ISS-050) → QuarantineRequired.
        //       (a5) Customer owner teams drifted (#2429) → QuarantineRequired.
        //       (a6) Ontology policy absent / inactive / drifting (#2300) → QuarantineRequired.
        //       (a7) External record Documents row absent / inactive / drifting (#3426) → QuarantineRequired.
        //       (a8) External record Invoices row absent / inactive / drifting (#2960) → QuarantineRequired.
        //       (a9) External record Events row absent / inactive / drifting (#2960) → QuarantineRequired.
        //       (a10) Invoice Files row absent / inactive / drifting (#2960) → QuarantineRequired.
        //       (b) Live checks FAILED (incl. the keyless proof) → QuarantineRequired.
        //       (c) Cost drift (fail-run mode) → QuarantineRequired.
        //       (d) Trap/invariant/ARM-keyless InfraFault → Resumable (no verdict).
        //       (d2) Live checks Inconclusive → Resumable (task 230b).
        //       (d3) Secure-isolation census Inconclusive → Resumable (task 260).
        //       (d4) Customer mailbox check Inconclusive → Resumable (task 263).
        //       (d5) Worklist row check Inconclusive → Resumable (ISS-050).
        //       (d6) Customer owner teams check Inconclusive → Resumable (#2429).
        //       (d7) Ontology policy check Inconclusive → Resumable (#2300).
        //       (d8) External record Documents row check Inconclusive → Resumable (#3426).
        //       (d9) External record Invoices row check Inconclusive → Resumable (#2960).
        //       (d10) External record Events row check Inconclusive → Resumable (#2960).
        //       (d11) Invoice Files row check Inconclusive → Resumable (#2960).
        //       (e) Cost query infra fault → Resumable.
        //     Advisory-warn cost drift is NOT a failure branch — it's attached
        //     to the diagnostic + gate-state but the Ready transition still
        //     happens if all else green (per POML deviation note).

        if (trapResult.FirstFailure is TrapVerificationOutcome.Failed trapFail)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                MapTrapKindToRejectionCode(trapFail.Kind),
                $"T{(int)trapFail.Kind} silent-fail trap detected: {trapFail.Diagnostic}. " +
                $"Full trap catalog: {trapResult.ToLogSummary()}",
                cancellationToken).ConfigureAwait(false);
        }
        if (invariantResult.FirstFailure is InvariantVerificationOutcome.Failed invFail)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                MapInvariantKindToRejectionCode(invFail.Kind),
                $"I{(int)invFail.Kind} tenant-isolation invariant VIOLATED (CATASTROPHIC): {invFail.Diagnostic}. " +
                $"Full invariant catalog: {invariantResult.ToLogSummary()}",
                cancellationToken).ConfigureAwait(false);
        }
        if (censusOutcome is SecureIsolationCensusOutcome.NotIsolated notIsolated)
        {
            var inert = string.Equals(notIsolated.Status, KeylessProofContract.SecureRecordIsolationCensus.Inert,
                StringComparison.Ordinal);
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                inert ? H13Rejections.SecureIsolationInert : H13Rejections.SecureIsolationNotIsolated,
                (inert
                    ? "The secure-record isolation census is INERT: the BFF finds no Secure Record business unit, so no " +
                      "isolation was proved. H7b creates it before H13 — check H7b's output and the BFF's " +
                      "SecureRecord:BusinessUnitName. "
                    : "The secure-record isolation census is NOT isolated (spec NFR-05): secure records are readable beyond " +
                      "explicit grants, or the owner role misses a codified table. Fix each finding (never by moving a user " +
                      "into the Secure Record unit), then resume. ")
                + $"verdict={notIsolated.Verdict} findings: {string.Join(" | ", notIsolated.Findings)}",
                cancellationToken).ConfigureAwait(false);
        }
        if (censusOutcome is SecureIsolationCensusOutcome.Failed censusFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.SecureIsolationCensusFailed,
                $"The secure-record isolation census call failed (task 260): {censusFailed.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (keylessOutcome is StampKeylessOutcome.Failed keyed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.StampKeyAuthEnabled,
                $"The stamp is not keyless (owner D13): {string.Join(" | ", keyed.Violations)}. Key auth on a " +
                "resource: turn it off on the resource, and in its module so that the next deploy keeps it off. An app setting that is a " +
                "key: give it an empty value on the production and the staging slot (a resume does not repeat H2a or H4b, a redeploy keeps " +
                "existing settings, and a removed name may count as missing). A connection string: remove it from both slots. Then clear " +
                "the quarantine and resume this run.",
                cancellationToken).ConfigureAwait(false);
        }
        if (mailboxOutcome is CustomerMailboxVerificationOutcome.Failed mailboxFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.CustomerMailboxFailed,
                "The customer's shared mailbox is not in place (task 263, #1562): " + string.Join(" | ", mailboxFailed.Problems) +
                " Fix the cause (H14m's diagnostic, the scope group, the account row), then resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (worklistOutcome is GridConfigurationRowOutcome.Failed worklistFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.WorklistConfigurationFailed,
                // H12b completed in this run, so a resume does not run it again: the remedy is the script.
                $"The Console Worklist is not configured (ISS-050): {worklistFailed.Problem}. Run " +
                "scripts/Apply-WorklistGridConfiguration.ps1 against the stamp (activate the row first if it is inactive), " +
                "confirm with -Verify -RequireRow, then clear the quarantine and resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalDocumentsOutcome is GridConfigurationRowOutcome.Failed externalDocumentsFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalRecordDocumentsConfigurationFailed,
                // H12b completed in this run, so a resume does not run it again: the remedy is the script.
                $"The external record Documents grid is not configured (#3426): {externalDocumentsFailed.Problem}. Run " +
                "scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1 against the stamp (activate the row first if it is inactive), " +
                "confirm with -Verify -RequireRow, then clear the quarantine and resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalInvoicesOutcome is GridConfigurationRowOutcome.Failed externalInvoicesFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalRecordInvoicesConfigurationFailed,
                // H12b completed in this run, so a resume does not run it again: the remedy is the script.
                $"The external record Invoices grid is not configured (#2960): {externalInvoicesFailed.Problem}. Run " +
                "scripts/Apply-ExternalRecordInvoicesGridConfiguration.ps1 against the stamp (activate the row first if it is inactive), " +
                "confirm with -Verify -RequireRow, then clear the quarantine and resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalEventsOutcome is GridConfigurationRowOutcome.Failed externalEventsOutcomeFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalRecordEventsConfigurationFailed,
                // H12b completed in this run, so a resume does not run it again: the remedy is the script.
                $"The external record events grid is not configured (#2960): {externalEventsOutcomeFailed.Problem}. Run " +
                "scripts/Apply-ExternalRecordEventsGridConfiguration.ps1 against the stamp (activate the row first if it is inactive), " +
                "confirm with -Verify -RequireRow, then clear the quarantine and resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalFilesOutcome is GridConfigurationRowOutcome.Failed externalFilesOutcomeFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalInvoiceFilesConfigurationFailed,
                // H12b completed in this run, so a resume does not run it again: the remedy is the script.
                $"The external invoice files grid is not configured (#2960): {externalFilesOutcomeFailed.Problem}. Run " +
                "scripts/Apply-ExternalInvoiceFilesGridConfiguration.ps1 against the stamp (activate the row first if it is inactive), " +
                "confirm with -Verify -RequireRow, then clear the quarantine and resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (settingsMissing.Count > 0)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired, H13Rejections.AppSettingsMissing,
                KeptAppSettings.MissingDiagnostic(appServiceName, settingsMissing), cancellationToken).ConfigureAwait(false);
        }
        if (ownerTeamsOutcome is CustomerOwnerTeamsVerificationOutcome.Failed ownerTeamsFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.CustomerOwnerTeamsFailed,
                "The customer owner teams are not in the declared state (#2429): " + string.Join(" | ", ownerTeamsFailed.Problems) +
                " Settle each finding (scripts/Set-CustomerOwnerTeams.ps1 -Verify names them; a member, another role or a role " +
                "assigned elsewhere is an owner decision), then resume. For a finding about the Direct message setup, do the step it " +
                "names.",
                cancellationToken).ConfigureAwait(false);
        }
        if (policyOutcome is PolicyConfigurationOutcome.Failed policyFailed)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.PolicyConfigurationFailed,
                // H12b completed in this run, so a resume does not run it again: the remedy depends on the kind of finding.
                $"The ontology policies are not in sync with their definitions (#2300): {policyFailed.Problem}. " +
                PolicyRemedy(policyFailed.Kinds) + " Then clear the quarantine and resume.",
                cancellationToken).ConfigureAwait(false);
        }
        if (validationOutcome is E2EValidationOutcome.Failure valFail)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExtendedValidationFailed,
                $"Live checks against the BFF (SC #5, keyless proof — task 230b) reported {valFail.ChecksFailed.Count} " +
                $"failing check(s): {valFail.Diagnostic}.",
                cancellationToken).ConfigureAwait(false);
        }
        if (costReport is not null && costReport.ExceedsAdvisoryThreshold && _options.CostDriftFailsRun)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.CostDriftExceeded,
                $"Cost drift {costReport.DriftFraction:P1} exceeds threshold {_options.CostDriftAdvisoryThreshold:P0} " +
                $"AND CostDriftFailsRun=true. Summary: {costReport.Summary}.",
                cancellationToken).ConfigureAwait(false);
        }
        if (trapResult.FirstInfraFault is TrapVerificationOutcome.InfraFault trapInfra)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.TrapVerifierInfraFault,
                $"Trap verifier could not verdict T{(int)trapInfra.Kind}: {trapInfra.Diagnostic}. " +
                $"Full trap catalog: {trapResult.ToLogSummary()}",
                cancellationToken).ConfigureAwait(false);
        }
        if (invariantResult.FirstInfraFault is InvariantVerificationOutcome.InfraFault invInfra)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.InvariantVerifierInfraFault,
                $"Invariant verifier could not verdict I{(int)invInfra.Kind}: {invInfra.Diagnostic}. " +
                $"Full invariant catalog: {invariantResult.ToLogSummary()}",
                cancellationToken).ConfigureAwait(false);
        }
        if (keylessOutcome is StampKeylessOutcome.InfraFault keylessInfra)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.StampKeylessInfraFault,
                $"The ARM keyless check could not read the stamp: {keylessInfra.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (validationOutcome is E2EValidationOutcome.Inconclusive valInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.ExtendedValidationInconclusive,
                $"Live checks reached no verdict for {valInconclusive.ChecksInconclusive.Count} check(s): {valInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (censusOutcome is SecureIsolationCensusOutcome.Inconclusive censusInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.SecureIsolationInconclusive,
                $"The secure-record isolation census reached no verdict (task 260): {censusInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (mailboxOutcome is CustomerMailboxVerificationOutcome.Inconclusive mailboxInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.CustomerMailboxInconclusive,
                $"The customer mailbox check reached no verdict (task 263): {mailboxInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (mailboxOutcome is not CustomerMailboxVerificationOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.CustomerMailboxFailed,
                $"The customer mailbox check returned an unhandled outcome '{mailboxOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (worklistOutcome is GridConfigurationRowOutcome.Inconclusive worklistInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.WorklistConfigurationInconclusive,
                $"The worklist row check reached no verdict (ISS-050): {worklistInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (worklistOutcome is not GridConfigurationRowOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.WorklistConfigurationFailed,
                $"The worklist row check returned an unhandled outcome '{worklistOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalDocumentsOutcome is GridConfigurationRowOutcome.Inconclusive externalDocumentsInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.ExternalRecordDocumentsConfigurationInconclusive,
                $"The external record Documents row check reached no verdict (#3426): {externalDocumentsInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalDocumentsOutcome is not GridConfigurationRowOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalRecordDocumentsConfigurationFailed,
                $"The external record Documents row check returned an unhandled outcome '{externalDocumentsOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalInvoicesOutcome is GridConfigurationRowOutcome.Inconclusive externalInvoicesInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.ExternalRecordInvoicesConfigurationInconclusive,
                $"The external record Invoices row check reached no verdict (#2960): {externalInvoicesInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalInvoicesOutcome is not GridConfigurationRowOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalRecordInvoicesConfigurationFailed,
                $"The external record Invoices row check returned an unhandled outcome '{externalInvoicesOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalEventsOutcome is GridConfigurationRowOutcome.Inconclusive externalEventsOutcomeInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.ExternalRecordEventsConfigurationInconclusive,
                $"The external record Events row check reached no verdict (#2960): {externalEventsOutcomeInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalEventsOutcome is not GridConfigurationRowOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalRecordEventsConfigurationFailed,
                $"The external record Events row check returned an unhandled outcome '{externalEventsOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalFilesOutcome is GridConfigurationRowOutcome.Inconclusive externalFilesOutcomeInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.ExternalInvoiceFilesConfigurationInconclusive,
                $"The invoice Files row check reached no verdict (#2960): {externalFilesOutcomeInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (externalFilesOutcome is not GridConfigurationRowOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.ExternalInvoiceFilesConfigurationFailed,
                $"The invoice Files row check returned an unhandled outcome '{externalFilesOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (settingsUnreadable is not null)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, H13Rejections.AppSettingsInconclusive,
                $"The app settings of '{appServiceName}' could not be read, so H13 cannot tell whether the existing ones were kept " +
                $"(#4645): {settingsUnreadable}", cancellationToken).ConfigureAwait(false);
        }
        if (ownerTeamsOutcome is CustomerOwnerTeamsVerificationOutcome.Inconclusive ownerTeamsInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.CustomerOwnerTeamsInconclusive,
                $"The customer owner teams check reached no verdict (#2429): {ownerTeamsInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (ownerTeamsOutcome is not CustomerOwnerTeamsVerificationOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.CustomerOwnerTeamsFailed,
                $"The customer owner teams check returned an unhandled outcome '{ownerTeamsOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (policyOutcome is PolicyConfigurationOutcome.Inconclusive policyInconclusive)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.PolicyConfigurationInconclusive,
                $"The ontology policy check reached no verdict (#2300): {policyInconclusive.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        if (policyOutcome is not PolicyConfigurationOutcome.Passed)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.PolicyConfigurationFailed,
                $"The ontology policy check returned an unhandled outcome '{policyOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (censusOutcome is not SecureIsolationCensusOutcome.Isolated)
        {
            // Defence in depth: an outcome this handler does not know never reaches Ready.
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                H13Rejections.SecureIsolationCensusFailed,
                $"The secure-record isolation census returned an unhandled outcome '{censusOutcome.GetType().Name}'.",
                cancellationToken).ConfigureAwait(false);
        }
        if (costTenancyDiag is not null)
        {
            // Task 223 (D-12) W1 fix: emit InvalidTenancyModel (not CostQueryInfraFault) so
            // operators pattern-matching on `h13-invalid-tenancy-model` see it in
            // `run.ErrorDetail` directly, not buried inside a CostQueryInfraFault diagnostic.
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.InvalidTenancyModel, costTenancyDiag,
                cancellationToken).ConfigureAwait(false);
        }
        if (costInfraDiag is not null)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                H13Rejections.CostQueryInfraFault, costInfraDiag,
                cancellationToken).ConfigureAwait(false);
        }

        // (8.5) MED#10 SESSION-19 COSMOS-FIRST ORDERING (customer-provisioning-
        //       orchestration-r1 adversarial e2e verify workflow wepdcb8we).
        //
        //       PRINCIPLE: write your OWN state (Cosmos, ETag-protected, your
        //       partition) BEFORE mutating someone else's (the Dataverse registry).
        //       If your OWN write fails, no external state was touched — safe to
        //       resume without cleanup.
        //
        //       This eliminates the SESSION 18 documented split-brain window
        //       where MarkCompleteAsync's ReplaceRunAsync Conflict would leave
        //       the registry PATCHed to Ready but Cosmos still at Running.
        //
        //       NEW SEQUENCE:
        //         (a) Prepare run state in-memory (mutations, gate stamps).
        //         (b) Cosmos ReplaceRunAsync (SINGLE authoritative write).
        //             → Conflict/NotFound → return Failure — NO registry mutation.
        //         (c) Registry PATCHes (promoted columns → setupstatus=Ready) are
        //             BEST-EFFORT. On failure, return HandlerResult.Success and
        //             log a REGISTRY-STALE warning; the run IS complete (Cosmos
        //             is authoritative) but the operator SKILL Step 6a
        //             (.claude/skills/provision-environment/SKILL.md) picks up
        //             the residual PATCH via re-verify + apply-drift-fix.
        //
        //       Trade-off: promoted-columns / setupstatus values may briefly lag
        //       Cosmos-Completed. Downstream registry readers (H0 upgrade-mode
        //       via sprk_provisionedon, operator dashboards) see the lag; the
        //       operator SKILL Step 6a closes it. Cosmos-Completed with brief
        //       registry lag is strictly better than the SESSION 18 alternative
        //       of registry-Ready + Cosmos-Running for the same window.
        PrepareRunStateForCompletion(
            run, idempotencyKey, envelope, trapResult, invariantResult, costReport,
            validationOutcome);

        var cosmosResult = await WriteCompletionToCosmosAsync(
            run, etag, idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (cosmosResult is HandlerResult.Failure)
        {
            // Cosmos write lost race (Conflict) or row deleted (NotFound).
            // NO registry PATCH attempted — safe to resume.
            return cosmosResult;
        }

        // (9) Cosmos-Completed landed. Registry PATCHes are BEST-EFFORT.
        //      A failure here leaves the registry stale (log-warn); the operator
        //      SKILL Step 6a picks up the residual. Do NOT re-flip Cosmos back
        //      to Failed — that would churn state and violate Cosmos-first.
        var promotedColumns = BuildPromotedColumnsForReady(run, DateTimeOffset.UtcNow);
        if (promotedColumns.Count > 0)
        {
            RegistryUpdateOutcome columnsOutcome;
            try
            {
                columnsOutcome = await _registryClient.UpdateColumnsAsync(
                    run.EnvironmentId, promotedColumns,
                    envelope.CustomerId, envelope.RunId,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRegistryStaleWarning(
                    "promoted-columns PATCH threw", run, envelope,
                    $"{ex.GetType().Name}: {ex.Message}", promotedColumns.Keys, ex);
                return SuccessSummaryLog(idempotencyKey, run, envelope, trapResult, invariantResult, costReport, stopwatch, registryStale: true);
            }

            if (columnsOutcome is RegistryUpdateOutcome.Failure colFail)
            {
                LogRegistryStaleWarning(
                    "promoted-columns PATCH rejected", run, envelope,
                    colFail.Diagnostic, promotedColumns.Keys, exception: null);
                return SuccessSummaryLog(idempotencyKey, run, envelope, trapResult, invariantResult, costReport, stopwatch, registryStale: true);
            }
            if (columnsOutcome is RegistryUpdateOutcome.NotFound colMissing)
            {
                LogRegistryStaleWarning(
                    "promoted-columns PATCH target row not found", run, envelope,
                    $"{colMissing.Diagnostic}. environmentId={run.EnvironmentId}",
                    promotedColumns.Keys, exception: null);
                return SuccessSummaryLog(idempotencyKey, run, envelope, trapResult, invariantResult, costReport, stopwatch, registryStale: true);
            }
        }

        // (10) sprk_setupstatus → Ready. Best-effort — operator SKILL Step 6a picks up on failure.
        var envUpdate = new RegistrySetupStatusUpdateRequest(
            CustomerId: envelope.CustomerId,
            RunId: envelope.RunId,
            TenantId: tenantId,
            EnvironmentId: run.EnvironmentId);
        RegistrySetupStatusUpdateOutcome updateOutcome;
        try
        {
            updateOutcome = await _registryUpdater.TransitionToReadyAsync(envUpdate, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRegistryStaleWarning(
                "setupstatus=Ready PATCH threw", run, envelope,
                $"{ex.GetType().Name}: {ex.Message}", columnKeys: null, ex);
            return SuccessSummaryLog(idempotencyKey, run, envelope, trapResult, invariantResult, costReport, stopwatch, registryStale: true);
        }

        if (updateOutcome is RegistrySetupStatusUpdateOutcome.Failure updateFail)
        {
            LogRegistryStaleWarning(
                "setupstatus=Ready PATCH rejected", run, envelope,
                updateFail.Diagnostic, columnKeys: null, exception: null);
            return SuccessSummaryLog(idempotencyKey, run, envelope, trapResult, invariantResult, costReport, stopwatch, registryStale: true);
        }

        // (11) Full success — Cosmos-Completed AND registry-Ready both landed.
        return SuccessSummaryLog(idempotencyKey, run, envelope, trapResult, invariantResult, costReport, stopwatch, registryStale: false);
    }

    /// <summary>
    /// MED#10 SESSION-19 helper — emits the H13 success-summary log and returns
    /// <see cref="HandlerResult.Success"/>. Centralized so the (11) full-success
    /// path AND every (9)/(10) registry-stale fallback path produce a consistent
    /// operator-visible summary. Stopwatch is stopped here (no double-stop).
    /// </summary>
    private HandlerResult SuccessSummaryLog(
        string idempotencyKey,
        ProvisioningRun run,
        HandlerEnvelope envelope,
        TrapCatalogVerificationResult trapResult,
        InvariantCatalogVerificationResult invariantResult,
        CostEnvelopeReport? costReport,
        Stopwatch stopwatch,
        bool registryStale)
    {
        if (stopwatch.IsRunning)
        {
            stopwatch.Stop();
        }
        _logger.LogInformation(
            "H13 E2E acceptance succeeded: runId={RunId} customerId={CustomerId} durationMs={DurationMs} " +
            "traps={TrapSummary} invariants={InvariantSummary} costSummary={CostSummary} costAdvisory={CostAdvisory} " +
            "registryStale={RegistryStale}",
            envelope.RunId, envelope.CustomerId, stopwatch.ElapsedMilliseconds,
            trapResult.ToLogSummary(), invariantResult.ToLogSummary(),
            costReport?.Summary ?? "(none)",
            costReport?.ExceedsAdvisoryThreshold ?? false,
            registryStale);
        if (run.InterStepState.OwedItems is { Count: > 0 } owed)
        {
            // #4203: the run completed, but not as a plain success — a person still has something to do.
            _logger.LogWarning("H13 completed, {OwedCount} item(s) owed: runId={RunId} customerId={CustomerId} items={OwedItems}",
                owed.Count, envelope.RunId, envelope.CustomerId, string.Join("; ", owed.Select(o => $"{o.Item}: {o.Next}")));
        }
        return new HandlerResult.Success(idempotencyKey);
    }

    /// <summary>
    /// MED#10 SESSION-19 helper — emits the structured REGISTRY-STALE warning
    /// consumed by the operator SKILL Step 6a runbook
    /// (<c>.claude/skills/provision-environment/SKILL.md</c>). Structured
    /// properties: <c>runId</c>, <c>customerId</c>, <c>environmentId</c>,
    /// <c>failedPatch</c> (one of "promoted-columns" / "setupstatus=Ready"),
    /// <c>columnNames</c> (optional, promoted-columns only), <c>diagnostic</c>.
    /// The operator's Kusto alert on this shape can route to on-call without
    /// re-parsing the message text.
    /// </summary>
    private void LogRegistryStaleWarning(
        string failedPatch,
        ProvisioningRun run,
        HandlerEnvelope envelope,
        string diagnostic,
        IEnumerable<string>? columnKeys,
        Exception? exception)
    {
        var columnNames = columnKeys is null ? "(none)" : string.Join(",", columnKeys);
        if (exception is null)
        {
            _logger.LogWarning(
                "H13 REGISTRY-STALE (MED#10 SESSION-19): {FailedPatch} — Cosmos is Completed but registry PATCH did not land. " +
                "runId={RunId} customerId={CustomerId} environmentId={EnvironmentId} " +
                "columnNames={ColumnNames} diagnostic={Diagnostic}. " +
                "Operator SKILL Step 6a (.claude/skills/provision-environment/SKILL.md) picks up the residual PATCH.",
                failedPatch, envelope.RunId, envelope.CustomerId, run.EnvironmentId,
                columnNames, diagnostic);
        }
        else
        {
            _logger.LogWarning(exception,
                "H13 REGISTRY-STALE (MED#10 SESSION-19): {FailedPatch} — Cosmos is Completed but registry PATCH did not land. " +
                "runId={RunId} customerId={CustomerId} environmentId={EnvironmentId} " +
                "columnNames={ColumnNames} diagnostic={Diagnostic}. " +
                "Operator SKILL Step 6a (.claude/skills/provision-environment/SKILL.md) picks up the residual PATCH.",
                failedPatch, envelope.RunId, envelope.CustomerId, run.EnvironmentId,
                columnNames, diagnostic);
        }
    }

    /// <summary>
    /// Computes the deterministic H13 idempotency key:
    /// <c>validate-{customerId}-{buildId}</c>. Exposed internal so unit tests
    /// can construct expected keys without duplicating the format.
    /// </summary>
    internal static string BuildIdempotencyKey(string customerId, string buildId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);
        return $"validate-{customerId}-{buildId}";
    }

    /// <summary>The scripts that apply the three policy definitions to a stamp (H12b's manual equivalent).</summary>
    private const string PolicyScripts =
        "scripts/Apply-DoLanePolicies.ps1 -CustomerBusinessUnit <customer top unit>, the same with -DefinitionPath config/know-promotion.policies.json, " +
        "and scripts/intake/Apply-IntakeApprovalPolicy.ps1 -CustomerBusinessUnit <customer top unit>";

    /// <summary>
    /// #2300: the remedy of a failed policy check, one sentence per kind of finding it holds. A rule-domain collision comes first: the
    /// scripts must not run until an administrator has resolved it. Internal so unit tests can assert each kind's text.
    /// </summary>
    internal static string PolicyRemedy(PolicyFindingKinds kinds)
    {
        var remedies = new List<string>();
        if (kinds.HasFlag(PolicyFindingKinds.DomainCollision))
        {
            remedies.Add("A policy row of another rule domain holds one of the definitions' ids: an administrator must resolve the collision; " +
                         "do NOT run the policy scripts until it is resolved.");
        }

        if (kinds.HasFlag(PolicyFindingKinds.MissingOptionLabel))
        {
            remedies.Add("An option label of the definitions is not on the stamp's columns: bring the stamp's solution up to the definitions " +
                         "(or correct the definition) before any script runs.");
        }

        if (kinds.HasFlag(PolicyFindingKinds.Absent))
        {
            remedies.Add($"For ABSENT rows run {PolicyScripts}, then confirm with -Verify -RequireRows. The scripts create policies DISABLED; " +
                         "a stamp's policies are on by default, so enable each policy the scripts created.");
        }

        if (kinds.HasFlag(PolicyFindingKinds.Drift) || kinds == PolicyFindingKinds.None)
        {
            remedies.Add($"For a differing column, version or pointer run the same scripts with -Verify first ({PolicyScripts}) to see each " +
                         "difference, then apply. A published version is immutable: a changed version needs a new version entry in the definition, not an edit.");
        }

        if (kinds.HasFlag(PolicyFindingKinds.Absent) || kinds.HasFlag(PolicyFindingKinds.Drift) || kinds == PolicyFindingKinds.None)
        {
            remedies.Add("The scripts, like H12b, leave a policy an administrator retired or published through the product as is, and refuse a " +
                         "current-version pointer to a version outside the definition that is not such a publish: an administrator settles that one.");
        }

        return string.Join(" ", remedies);
    }

    /// <summary>
    /// Maps a failing <see cref="TrapKind"/> to its distinct rejection code
    /// (POML criterion "each trap fail branch"). Internal so unit tests can
    /// assert the mapping directly.
    /// </summary>
    internal static string MapTrapKindToRejectionCode(TrapKind kind) => kind switch
    {
        TrapKind.T1KeyVaultReferenceIdentity => H13Rejections.TrapT1Failed,
        TrapKind.T2DataverseAppUser => H13Rejections.TrapT2Failed,
        TrapKind.T3GraphAppRoleParity => H13Rejections.TrapT3Failed,
        TrapKind.T4ExchangePolicyCount => H13Rejections.TrapT4Failed,
        TrapKind.T5SlotMiKvRbac => H13Rejections.TrapT5Failed,
        TrapKind.T6SpeConfidentialClient => H13Rejections.TrapT6Failed,
        TrapKind.T7CustomerIdentityExplicit => H13Rejections.TrapT7Failed,
        _ => throw new InvalidOperationException($"Unmapped trap kind '{kind}'."),
    };

    /// <summary>
    /// Maps a failing <see cref="InvariantKind"/> to its distinct rejection
    /// code. Internal so unit tests can assert the mapping directly.
    /// </summary>
    internal static string MapInvariantKindToRejectionCode(InvariantKind kind) => kind switch
    {
        InvariantKind.I2AiSearchTenantFilter => H13Rejections.InvariantI2Failed,
        InvariantKind.I3CosmosPartitionKey => H13Rejections.InvariantI3Failed,
        InvariantKind.I4SpeContainerResolver => H13Rejections.InvariantI4Failed,
        InvariantKind.I5GraphTokenTenant => H13Rejections.InvariantI5Failed,
        _ => throw new InvalidOperationException($"Unmapped invariant kind '{kind}'."),
    };

    /// <summary>
    /// REG-01 (customer-provisioning-orchestration-r1 Wave 2 B24 punchlist,
    /// 2026-08-27) — assembles the promoted-columns dictionary for the pre-
    /// Ready PATCH. Best-effort — only writes what we actually have; unknown
    /// values are OMITTED (never overwrite with null). sprk_provisionedon is
    /// ALWAYS set (H13's write moment) because it is the load-bearing column
    /// for H0 upgrade-mode detection on the next run (§14A).
    ///
    /// Column-to-source mapping (source keys shown in comments):
    ///   sprk_provisionedon       ← <paramref name="readyStamp"/> (always)
    ///   sprk_bffversion          ← run.InterStepState.BffBuildId (H9 output — the deployed build)
    ///   sprk_solutionversion     ← ImportedSolutionSet.ComputeVersion(run.InterStepState.ImportedSolutions)
    ///                              (H6 output — "SpaarkeMaster {Managed|Unmanaged} {version}", T218b)
    ///   sprk_azuresubscriptionid ← run.Parameters.NonSecret["subscriptionId"] (intake — the run's subscription)
    ///   sprk_resourcegroupname   ← run.InterStepState.ResourceGroupName (H2a output)
    ///   sprk_appservicename      ← run.InterStepState.AppServiceName (H2a output)
    ///   sprk_keyvaultname        ← run.InterStepState.KeyVaultName (H2a output — the CUSTOMER vault)
    ///   sprk_bffappid            ← run.InterStepState.BffAppRegId (H3 output — the customer BFF app registration;
    ///                              T257: the Copilot agent render builds its scope api://{id}/user_impersonation from it)
    ///   sprk_containertypeid     ← run.Parameters.NonSecret["containerTypeId"] (intake — the
    ///                              container type pre-exists per environment; no handler
    ///                              produces it, so InterStepState.ContainerTypeId is NOT read)
    ///   sprk_clientcachebusttoken ← run.RunId (task 245b: every run is a deploy or an upgrade, so the run
    ///                              id is new for each one — clients holding an older token refresh — and
    ///                              stable across H13 retries of the same run)
    ///
    /// Column NAMES are lowercase Dataverse logical names (REG-06 rule).
    /// Internal for pure-function test coverage.
    /// </summary>
    internal static IReadOnlyDictionary<string, object?> BuildPromotedColumnsForReady(
        ProvisioningRun run, DateTimeOffset readyStamp)
    {
        ArgumentNullException.ThrowIfNull(run);
        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            // Always — H0 upgrade-mode detection depends on it.
            ["sprk_provisionedon"] = readyStamp,
        };

        // Omit-when-absent throughout, so a partial-fill H13 does NOT clobber an
        // existing registry value with null.
        //
        // Intake values (run.Parameters.NonSecret — written only at POST /api/runs).
        var nonSecret = run.Parameters?.NonSecret ?? new Dictionary<string, string>();
        // The stamp's subscription is the run's subscriptionId; there is no separate intake value for it.
        AddParameterIfPresent(columns, nonSecret, SubscriptionIdParameterKey, "sprk_azuresubscriptionid");
        // The SPE container type pre-exists per environment and is supplied at
        // intake; InterStepState.ContainerTypeId has no producer (task 245a, G25).
        AddParameterIfPresent(columns, nonSecret, IntakeParameterCatalog.ContainerTypeId, "sprk_containertypeid");

        // H2a outputs (run.InterStepState). HandleAsync guards all three before
        // reaching here; omit-when-absent keeps this pure helper total.
        var interStep = run.InterStepState;
        // Task 245b: handler outputs, not intake.
        AddValueIfPresent(columns, interStep?.BffBuildId, "sprk_bffversion");
        AddValueIfPresent(columns, ImportedSolutionSet.ComputeVersion(interStep?.ImportedSolutions), "sprk_solutionversion");
        AddValueIfPresent(columns, run.RunId, "sprk_clientcachebusttoken");
        AddValueIfPresent(columns, interStep?.ResourceGroupName, "sprk_resourcegroupname");
        AddValueIfPresent(columns, interStep?.AppServiceName, "sprk_appservicename");
        AddValueIfPresent(columns, interStep?.KeyVaultName, "sprk_keyvaultname");
        // T257: the per-customer Copilot agent package is rendered from the registry row; the BFF app id lives only here.
        AddValueIfPresent(columns, interStep?.BffAppRegId, "sprk_bffappid");

        return columns;

        static void AddParameterIfPresent(
            IDictionary<string, object?> columns,
            IDictionary<string, string> nonSecret,
            string paramKey,
            string columnName)
        {
            if (nonSecret.TryGetValue(paramKey, out var raw))
            {
                AddValueIfPresent(columns, raw, columnName);
            }
        }

        static void AddValueIfPresent(
            IDictionary<string, object?> columns,
            string? value,
            string columnName)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                columns[columnName] = value;
            }
        }
    }

    private static bool TryGetNonEmpty(
        IDictionary<string, string> parameters, string key, out string value)
    {
        if (parameters.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            value = raw;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private async Task<HandlerResult> FailAsync(
        ProvisioningRun run, string etag, FailureClass failureClass,
        string rejectionCode, string diagnostic, CancellationToken cancellationToken)
    {
        run.Status = failureClass == FailureClass.QuarantineRequired
            ? RunStatus.Quarantined
            : RunStatus.Failed;
        run.CurrentPhase = HandlerIdentifier;
        run.ErrorDetail = $"[{rejectionCode}] {diagnostic}";
        if (failureClass == FailureClass.QuarantineRequired)
        {
            run.Quarantine = new QuarantineInfo
            {
                State = QuarantineState.Quarantined,
                Reason = diagnostic,
                QuarantinedByHandler = HandlerIdentifier,
                QuarantinedAt = DateTimeOffset.UtcNow,
            };
        }

        run.RecordFailureGate($"h13-{rejectionCode}", HandlerIdentifier);

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H13 failure state write LOST optimistic-concurrency race: " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H13 failure state write raced with row delete: runId={RunId} customerId={CustomerId}",
                run.RunId, run.CustomerId);
        }

        return new HandlerResult.Failure(failureClass, rejectionCode, diagnostic);
    }

    /// <summary>
    /// MED#10 SESSION-19 helper (extracted from prior <c>MarkCompleteAsync</c>) —
    /// mutates the in-memory <see cref="ProvisioningRun"/> to reflect terminal
    /// H13 acceptance success. Sets <see cref="ProvisioningRun.Status"/> to
    /// <see cref="RunStatus.Completed"/>, stamps <see cref="ProvisioningRun.CompletedOn"/>,
    /// appends the H13 <see cref="CompletedPhase"/> row, stamps every H13 gate
    /// as <see cref="GateState.Verified"/> (the app-settings gate only when it was checked), and attaches the advisory-drift
    /// <c>ErrorDetail</c> when cost drift exceeded the advisory threshold.
    ///
    /// PURE (in-memory only). No I/O. Feeds <see cref="WriteCompletionToCosmosAsync"/>
    /// which is the SINGLE Cosmos write in the Cosmos-first sequence.
    /// </summary>
    private void PrepareRunStateForCompletion(
        ProvisioningRun run,
        string idempotencyKey,
        HandlerEnvelope envelope,
        TrapCatalogVerificationResult trapResult,
        InvariantCatalogVerificationResult invariantResult,
        CostEnvelopeReport? costReport,
        E2EValidationOutcome validationOutcome)
    {
        _ = trapResult; _ = invariantResult; _ = validationOutcome;

        var completedAt = DateTimeOffset.UtcNow;
        var startedAt = completedAt - TimeSpan.FromMilliseconds(1);

        // ISS-035: H13 completes the run itself, so it must still record its own success the way every handler does --
        // otherwise a failed-then-resumed H13 stayed in FailedHandlers (and its failure-marker gates Pending) on a
        // Completed run. The terminal status below overrides the Running status this call sets.
        run.MarkPhaseSucceeded(HandlerIdentifier, completedAt);

        run.Status = RunStatus.Completed;
        run.CurrentPhase = HandlerIdentifier;
        run.CompletedOn = completedAt;
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.ErrorDetail = null;

        // Record every H13 gate as Verified — operators can grep the run for
        // each of the 5 gates independently without opening the full doc.
        // NOTE (MED#10 SESSION-19): RegistryReadyTransitioned is stamped Verified
        // OPTIMISTICALLY here — the registry PATCH runs AFTER this method returns
        // AND after WriteCompletionToCosmosAsync. If the registry PATCH fails,
        // the H13 REGISTRY-STALE warning fires and the operator SKILL Step 6a
        // picks up the residual PATCH. The gate name reflects H13's action
        // ("I attempted the transition per contract"), not Dataverse's observed
        // state which the operator SKILL reconciles.
        var verified = new GateEntry
        {
            Status = GateState.Verified,
            VerifiedAt = completedAt,
            VerifierHandler = HandlerIdentifier,
        };
        run.GateStates[H13Gates.ExtendedValidationVerified] = verified;
        run.GateStates[H13Gates.StampKeylessVerified] = verified;
        run.GateStates[H13Gates.SecureIsolationVerified] = verified;
        run.GateStates[H13Gates.CustomerMailboxVerified] = verified;   // task 263
        run.GateStates[H13Gates.WorklistConfigurationVerified] = verified;   // ISS-050
        run.GateStates[H13Gates.ExternalRecordDocumentsConfigurationVerified] = verified;   // #3426
        run.GateStates[H13Gates.ExternalRecordInvoicesConfigurationVerified] = verified;   // #2960
        run.GateStates[H13Gates.ExternalRecordEventsConfigurationVerified] = verified;   // #2960
        run.GateStates[H13Gates.ExternalInvoiceFilesConfigurationVerified] = verified;   // #2960
        run.GateStates[H13Gates.CustomerOwnerTeamsVerified] = verified;   // #2429
        run.GateStates[H13Gates.PolicyConfigurationVerified] = verified;   // #2300
        // #4645: Verified only when there were names to compare. Otherwise Cleared (nothing is owed on a Completed run),
        // with evidence that says it was not checked, and why.
        if (run.InterStepState.ProductionAppSettingNames is { Count: > 0 })
        {
            run.GateStates[H13Gates.AppSettingsKeptVerified] = verified;
        }
        else
        {
            var reason = run.InterStepState.ProductionAppSettingNames is null
                ? "H2a recorded no app-setting names in this run"
                : "production held no app settings when H2a first read them";
            run.GateStates[H13Gates.AppSettingsKeptVerified] = new GateEntry
            {
                Status = GateState.Cleared,
                VerifiedAt = completedAt,
                VerifierHandler = HandlerIdentifier,
                Evidence = JsonSerializer.SerializeToElement(new { outcome = "not-checked", reason }),
            };
            _logger.LogWarning("H13 did not check whether the existing app settings were kept: runId={RunId} customerId={CustomerId} reason={Reason}",
                envelope.RunId, envelope.CustomerId, reason);
        }
        run.GateStates[H13Gates.TrapCatalogVerified] = verified;
        run.GateStates[H13Gates.InvariantCatalogVerified] = verified;
        run.GateStates[H13Gates.CostEnvelopeVerified] = new GateEntry
        {
            Status = GateState.Verified,   // Advisory-warn is Verified (Ready still transitions) — the warning is captured in the ErrorDetail advisory suffix + summary.
            VerifiedAt = completedAt,
            VerifierHandler = HandlerIdentifier,
        };
        run.GateStates[H13Gates.RegistryReadyTransitioned] = verified;

        // If cost drift is advisory-warn, attach the advisory to ErrorDetail so
        // the operator sees it in the run document (Ready still transitions).
        if (costReport is not null && costReport.ExceedsAdvisoryThreshold)
        {
            run.ErrorDetail = $"[advisory: cost-drift] {costReport.Summary} " +
                              $"(drift {costReport.DriftFraction:P1} > threshold {_options.CostDriftAdvisoryThreshold:P0}). " +
                              "Advisory-only per project deviation note; Ready transitioned despite drift.";
        }
    }

    /// <summary>
    /// MED#10 SESSION-19 helper (extracted from prior <c>MarkCompleteAsync</c>) —
    /// the SINGLE Cosmos write in the Cosmos-first sequence. Called AFTER
    /// <see cref="PrepareRunStateForCompletion"/> has mutated the run in-memory
    /// and BEFORE any registry PATCH. Returns:
    /// <list type="bullet">
    ///   <item><description><see langword="null"/> on Success — caller proceeds to registry PATCHes.</description></item>
    ///   <item><description><see cref="HandlerResult.Failure"/> Resumable on Conflict / NotFound — caller returns it verbatim; NO registry mutation is attempted (this is the whole point of Cosmos-first).</description></item>
    /// </list>
    /// </summary>
    private async Task<HandlerResult?> WriteCompletionToCosmosAsync(
        ProvisioningRun run, string etag, string idempotencyKey,
        CancellationToken cancellationToken)
    {
        _ = idempotencyKey;

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            // MED#10 SESSION-19 Cosmos-first ordering: Conflict here means the
            // concurrent winner already advanced the run. Because Cosmos is
            // FIRST in this sequence, NO registry PATCH has been attempted by
            // THIS caller — the registry is untouched. The concurrent winner
            // owns the eventual registry PATCH.
            _logger.LogWarning(
                "H13 Cosmos-first Completed write lost optimistic-concurrency race — NO registry PATCH attempted (MED#10 SESSION-19 eliminated the split-brain window): " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
            return new HandlerResult.Failure(
                FailureClass.Resumable, H13Rejections.ConcurrentWriteConflict,
                $"Concurrent write advanced run '{run.RunId}' between H13 read + write. " +
                $"Winning status: {conflict.Current.Run.Status}. Resume will re-run H13. " +
                "MED#10 SESSION-19 Cosmos-first ordering guarantees NO registry mutation " +
                "was attempted — the registry is untouched by this attempt.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H13 Cosmos-first Completed write raced with row delete: runId={RunId} customerId={CustomerId}",
                run.RunId, run.CustomerId);
            return new HandlerResult.Failure(
                FailureClass.Resumable, H13Rejections.RunDeletedDuringAcceptance,
                $"ProvisioningRun '{run.RunId}' was deleted while H13 was in flight.");
        }

        return null;
    }
}
