// -----------------------------------------------------------------------------
// H3EntraAppRegHandler.cs
//
// L2 CONTROL-PLANE H3 Entra app-registration handler (task 046, wave C4;
// REWRITTEN task 130, Wave G-3, xhigh, per DS-1b/DS-4 — Graph SDK port +
// Model 1/Model 2 tenancy branch + real consent verifier + FIC).
//
// TASK 130 REWRITE SUMMARY:
//   - Replaced the shell-out IEntraAppRegProvisioner
//     (RegisterEntraAppRegScriptProvisioner, RETIRED) with the Graph-SDK
//     GraphAppRegistrationProvisioner.
//   - Replaced the always-Verified IAdminConsentVerifier
//     (NullAdminConsentVerifier, RETIRED) with GraphAdminConsentVerifier — a
//     REAL oauth2PermissionGrants query. This closes DS-4 §3's primary
//     defect finding: "the consent gate can advance on fiction."
//   - Added the Model 1 vs Model 2 tenancy-model runtime branch — RETIRED
//     2026-09-29 (task 222 per D-13). See TASK 222 REWRITE below.
//   - Added Model 2's federated-identity-credential (FIC) step trusting the
//     shared BFF UAMI (auth-v4 §3.1 recipe).
//   - Added the BFF-API-ClientId / BFF-API-Audience RunParameters.Secrets
//     writes H4 consumes via its FromRunParameters resolver (task 129's
//     manifest.yaml reclassification — H3 is the documented value producer).
//     REMOVED by task 245a: H4 runs before H3 and could never read them; H3
//     commits both values to the customer vault itself (written-by-h3).
//   - REMOVED H3's own Dataverse-app-user-assignment step. DELIBERATE
//     DEVIATION from the POML's literal step 5 text — see the "SCOPE
//     DEVIATION" note below for the full rationale (Path C per root
//     CLAUDE.md §6.5).
//   - REMOVED the 14-AppRoleAssignedTo-grant step the POML's step 2/acceptance
//     criteria described. DELIBERATE DEVIATION — see "SCOPE DEVIATION" below.
//
// TASK 222 REWRITE SUMMARY (2026-09-29, D-13 per INCOMING-D12-D13-REMEDIATION §5 Item 1):
//   - REMOVED the Model 1 shared-multitenant-BFF-app-reg branch (HandleModel1Async +
//     BuildSharedKvUriReference + the L272 if/else on tenancyModel). H3 now provisions
//     ONE Entra app registration PER CUSTOMER, UNCONDITIONALLY, in both models —
//     Model 1 (Spaarke's tenant) + Model 2 (customer's tenant). Per D-13 (BINDING per
//     owner, re-affirmed 2026-09-28): every customer gets their own BFF app-reg because
//     the Dataverse ownership chain (app-reg → Application User → Business Unit → record
//     ownership) is fully determined by the app-reg. Sharing an app-reg across customers
//     would either (a) produce cross-customer BU membership, or (b) rely on a filter that
//     the D-12 §3 "filter, not a boundary" rule rejects everywhere else. Full mechanism +
//     rejected counter-arguments: `projects/unified-access-control-r2/notes/D-13-per-customer-bff-app-registration.md`.
//   - (Task 222 kept the `Model1Shared` const and `IsRecognizedTenancyModel`; task 223
//     deleted both — see the note above the options field below. Tenancy is parsed once
//     by TenancyModelParser; H3 has one per-customer creation path for both models.)
//
// SCOPE DEVIATION #1 (14 AppRoleAssignedTo grants — Path C, comply with the
// MORE AUTHORITATIVE source): design.md §4.1's H3 SDK-surface table (line
// ~197) lists ONLY "Microsoft.Graph 6.x (Applications/ServicePrincipals/
// Oauth2PermissionGrants)" for H3 — no AppRoleAssignedTo. H10
// (H10DataverseAppUserGraphParityHandler + GraphRestAppRoleGranter +
// GraphRestAppRoleParityVerifier, task 053, ALREADY LANDED before this task)
// already grants ALL 14 application-only roles from
// Sprk.Bff.Api.Infrastructure.Auth.GraphAppRoles.cs onto the customer's UAMI
// service principal — a DIFFERENT service principal than this app-reg's own
// (GraphAppRoles.cs's own doc comment: "roles MUST be granted on the UAMI SP
// — not on the app registration"). Duplicating that grant loop here would
// (a) violate CLAUDE.md §11 Component Justification (near-identical logic to
// an already-correct, already-tested collaborator) and (b) grant roles onto
// the WRONG principal if pointed at this app-reg's SP instead of the UAMI's
// — a functional bug, not just redundant code. This task's own POML text
// ("~14 grants") describes the COMBINED H3+H10 "Gap 3" scope at the spec
// level (design.md line 119's row literally says "Entra app registration
// (~14 grants)" as the umbrella description spanning both handlers); the
// concrete SDK-surface table is the authoritative per-handler boundary.
// H3's own real consent verifier instead covers the DELEGATED
// (OAuth2PermissionScope) grants — EntraAppRegPermissionCatalog.cs.
//
// SCOPE DEVIATION #2 (Dataverse app-user assignment — Path C, avoid
// duplicating already-correct + DAG-respecting behavior): H10's own
// HandleAsync (steps 9-10) ALREADY registers BOTH the BFF app-reg
// (interStepState.BffAppRegId, H3's own output) AND the UAMI as Dataverse
// System Administrator App Users via DataverseWebApiAppUserCreator — the
// EXACT idiom the POML's step 5 asks H3 to reuse. Attempting the SAME
// registration inside H3 would be genuinely redundant AND, per design.md's
// DAG ("H4 → H3" is a SEPARATE branch from "H5 → H6 → H7 → H10"), would run
// BEFORE InterStepState.DataverseEnvUrl is populated in the common case
// (H5/H6 have not necessarily completed when H3 dispatches) — an early H3
// attempt would almost always short-circuit on a MissingDataverseEnvUrl-style
// guard, making the duplicate code dead weight in the success path and a
// source of drift risk if it ever DID have the value (two independent
// find-by-applicationid/create/associate call sites is exactly what DS-4's
// own "REUSE... do not write a second, parallel implementation" instruction
// forbids). H3's sole obligation toward this step is to write
// InterStepState.BffAppRegId — the exact value H10 already consumes.
//
// ROLLBACK CLASSIFICATION (§4C mapping — declared at code level):
//   ┌──────────────────────────────────────┬───────────────────────────┐
//   │ Failure mode                         │ §4C class                 │
//   ├──────────────────────────────────────┼───────────────────────────┤
//   │ Missing/invalid tenancyModel (I6)    │ Resumable                 │
//   │ Missing tenantId (§4D I1)            │ Resumable                 │
//   │ Missing InterStepState.KeyVaultName  │ Resumable                 │
//   │ Missing UAMI principalId             │ Resumable                 │
//   │ Provisioner PS-era shell-out failure │ N/A (no shell-out remains)│
//   │ Provisioner Graph failure            │ Resumable                 │
//   │ Provisioner outputs incomplete       │ Resumable                 │
//   │ Admin consent Pending (WaitingOnGate │ (NOT a failure — Success  │
//   │ transition)                          │ with WaitingOnGate state) │
//   │ FIC creation/verification failed     │ Resumable                 │
//   │ Deferred KV-write commit failed      │ QuarantineRequired (app + │
//   │                                      │ consent both real, but KV │
//   │                                      │ state is now ambiguous)   │
//   │ Cleartext-secret-leak detected       │ QuarantineRequired        │
//   │ S2S app-reg accidentally provisioned │ QuarantineRequired        │
//   │ Concurrent Cosmos writer conflict    │ Resumable                 │
//   │ Run row deleted mid-flight           │ Resumable                 │
//   └──────────────────────────────────────┴───────────────────────────┘
//
// KV-WRITE ORDERING (DS-4 §3 BINDING, task 130): Graph app ensure -> consent
// gate -> real Oauth2PermissionGrants verify -> KV writes -> (H10 owns
// Dataverse app-user assign, see SCOPE DEVIATION #2). Model 2's
// GraphAppRegistrationProvisioner.ProvisionAsync STAGES (does not write) the
// 3 KV secrets; this handler commits them via CommitPendingSecretsAsync ONLY
// after the consent verifier returns Verified — never before.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Registry;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.EntraAppReg;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H3EntraAppRegHandler : IProvisioningHandler
{
    /// <summary>Handler identifier — matches design.md § 4.1 catalog verbatim.</summary>
    public const string HandlerIdentifier = HandlerIds.H3;

    /// <summary>Non-secret parameter key carrying the Entra tenant id (§4D I1).</summary>
    public const string TenantIdParameterKey = "tenantId";

    // Task 245a (G25, run-context contract): the customer Key Vault name is NOT a run
    // parameter — it is H2a's output, read from run.InterStepState.KeyVaultName (required in
    // both tenancy models post-task-222 per D-13 — H3 writes BFF-API-ClientId/Audience KV
    // secret references, and BFF-API-ClientSecret conditionally when non-secret-free). The
    // former KeyVaultNameParameterKey ("keyVaultName") constant was removed with that move.

    // Task 223 (D-12, 2026-09-29): H3-local Model1Shared / Model2Dedicated string consts DELETED
    // + IsRecognizedTenancyModel helper DELETED. Callers use the shared
    // Sprk.Provisioning.ControlPlane.Core.Models.TenancyModel enum + TenancyModelParser instead.
    // The rejection code EntraAppRegRejectionCodes.MissingOrInvalidTenancyModel is UNCHANGED
    // (external contract).

    /// <summary>
    /// Simple heuristics to detect a cleartext secret pattern accidentally
    /// smuggled into the provisioner output. NOT a cryptographic scan — a
    /// forcing-function to catch obvious regressions.
    /// </summary>
    private static readonly Regex[] CleartextSecretPatterns =
    {
        new(@"[A-Za-z0-9~._\-]{40,}", RegexOptions.CultureInvariant | RegexOptions.Compiled,
            matchTimeout: TimeSpan.FromSeconds(1)),
    };

    private readonly IProvisioningRunRepository _repository;
    private readonly IEntraAppRegProvisioner _provisioner;
    private readonly IAdminConsentVerifier _consentVerifier;
    private readonly EntraAppRegOptions _options;
    private readonly IDataverseEnvironmentRegistryClient _registry;
    private readonly ILogger<H3EntraAppRegHandler> _logger;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    public H3EntraAppRegHandler(
        IProvisioningRunRepository repository,
        IEntraAppRegProvisioner provisioner,
        IAdminConsentVerifier consentVerifier,
        IOptions<EntraAppRegOptions> options,
        IDataverseEnvironmentRegistryClient registry,
        ILogger<H3EntraAppRegHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(provisioner);
        ArgumentNullException.ThrowIfNull(consentVerifier);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _provisioner = provisioner;
        _consentVerifier = consentVerifier;
        _options = options.Value;
        _registry = registry;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<HandlerResult> HandleAsync(
        HandlerEnvelope envelope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(envelope.CustomerId);

        if (!string.Equals(envelope.HandlerId, HandlerIdentifier, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"H3EntraAppRegHandler invoked with mismatched HandlerId '{envelope.HandlerId}' " +
                $"(expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation(
            "H3 Entra app-reg starting: runId={RunId} customerId={CustomerId}",
            envelope.RunId, envelope.CustomerId);

        var read = await _repository.ReadRunAsync(
            envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            _logger.LogWarning(
                "H3 aborted — ProvisioningRun not found: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: EntraAppRegRejectionCodes.RunNotFound,
                Diagnostic: $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }

        var run = read.Run;
        var etag = read.ETag;
        var parameters = run.Parameters.NonSecret;

        // (1) I6 ENFORCEMENT (design.md §4D, spec.md FR-40, BINDING) + Task 223 (D-12):
        // tenancyModel MUST parse to a recognized TenancyModel enum member — NO default.
        // Post-D-12 H3 routes both members through the same per-customer creation path
        // (D-13, task 222), so the enum value is used for LOGGING + downstream diagnostics
        // rather than selecting a branch — H2b's scaffolding-blank-default was retired in
        // Item 2 alongside this consolidation. The rejection code identifier
        // (MissingOrInvalidTenancyModel) is unchanged.
        if (!Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.TryParse(run.TenancyModel, out var tenancyModel))
        {
            var diagnostic =
                $"ProvisioningRun.tenancyModel is '{run.TenancyModel ?? "(null)"}' — I6 (design.md §4D, spec.md " +
                $"FR-40) requires an explicit {Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.FormatExpectedValues()} " +
                "value with NO default. Upstream (H0/H0.5 for Model 2 self-service, or the operator intake for " +
                "Model 1) MUST populate this before H3 dispatches.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.MissingOrInvalidTenancyModel, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (2) §4D I1 tenant guard — H3 MUST NOT fall back to a default tenant.
        if (!TryGetNonEmpty(parameters, TenantIdParameterKey, out var tenantId))
        {
            var diagnostic =
                "Run parameter 'tenantId' is required by H3 (§4D I1 no-hardcoded-tenant). " +
                "Upstream handler (H0.5 for Model 2, L2 endpoint for Model 1) MUST populate this " +
                "before H3 dispatches.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.MissingTenantId, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (3) Expected-delegated-scope-count guard (renamed from the
        // Wave-C4 scaffold's ExpectedAppRoleCount — see EntraAppRegOptions.cs
        // + EntraAppRegPermissionCatalog.cs file headers for the scope
        // correction). Zero/negative would silently pass the admin-consent
        // Verified branch even when NO grants exist — refuse.
        if (_options.ExpectedDelegatedScopeCount < 1)
        {
            var diagnostic =
                $"EntraAppRegOptions:ExpectedDelegatedScopeCount is {_options.ExpectedDelegatedScopeCount} — MUST be >= 1. " +
                "Configuration drift; defaults to EntraAppRegPermissionCatalog.All.Count.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.NullAppRoleIdInCatalog, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId, tenantId);

        // (4) Level-3 idempotency: durable no-op on duplicate.
        if (run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation(
                "H3 idempotent no-op: runId={RunId} idempotencyKey={IdempotencyKey}",
                envelope.RunId, idempotencyKey);
            return new HandlerResult.Success(idempotencyKey);
        }

        // (5) Per-customer app-reg provisioning (both models, per D-13 — see
        // TASK 222 REWRITE in the file header). The tenancyModel string is
        // still validated at step (1) via I6, but no longer selects between
        // different provisioning paths — both values route through the same
        // per-customer creation code below. Item 2 (the shared TenancyModel
        // enum consolidation) will remove the string-comparison layer next.
        // Task 245a (G25): the customer Key Vault name is H2a's output
        // (InterStepState.KeyVaultName, ARM output keyVaultName) — never a run parameter.
        var keyVaultName = run.InterStepState.KeyVaultName;
        if (string.IsNullOrWhiteSpace(keyVaultName))
        {
            var diagnostic =
                "InterStepState.keyVaultName (the customer Key Vault — target for BFF-API-ClientSecret/" +
                "ClientId/Audience) is not populated. It is H2a's output (Bicep ARM output keyVaultName); " +
                "H2a MUST complete before H3 dispatches.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.MissingKeyVaultName, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(run.InterStepState.MiObjectId))
        {
            var diagnostic =
                "InterStepState.miObjectId (the BFF UAMI's principalId — the FIC 'subject' per " +
                "auth-v4 §3.1) is not populated. H2a (uami.bicep) MUST complete before H3 " +
                "can create the FIC.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.MissingUamiObjectId, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (4c) T240a: the customer's code pages sign in through this app registration (H7's default
        //      sprk_MsalClientId) with redirectUri = their Dataverse origin, so that origin is the app's SPA
        //      redirect. Derived with the rule POST /api/runs and H5 apply to the same intake value.
        parameters.TryGetValue(IntakeParameterCatalog.DataverseEnvUrl, out var dataverseEnvUrl);
        if (!Sprk.Provisioning.ControlPlane.Core.Models.DataverseEnvironmentUrlRule.TryNormalize(
                dataverseEnvUrl,
                envelope.CustomerId,
                IntakeParameterCatalog.ResolveEnvironmentName(parameters),
                out var normalizedDataverseUrl,
                out var dataverseUrlError))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.DataverseEnvUrlInvalid,
                $"Run parameter '{IntakeParameterCatalog.DataverseEnvUrl}' {dataverseUrlError} H3 derives the code " +
                "pages' SPA redirect from it; nothing was written to Entra.",
                cancellationToken).ConfigureAwait(false);
        }

        if (!TryNormalizeClientAppIds(_options.PreAuthorizedClientAppIds, out var preAuthorizedClientAppIds, out var badClientAppId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.PreAuthorizedClientAppIdInvalid,
                $"EntraAppRegOptions:PreAuthorizedClientAppIds contains '{badClientAppId}', which is not an application " +
                "(client) id GUID. Fix the Worker setting (Bicep preAuthorizedClientAppIds); nothing was written to Entra.",
                cancellationToken).ConfigureAwait(false);
        }

        // (4d) Demo environment plan decision 1: the Demo-only clients join the list only when the customer's registry
        //      row is Environment Type = Demo and active. Read only when such clients are configured; a failed read
        //      refuses (it never guesses), a missing row or any other type leaves them out.
        if (!TryNormalizeClientAppIds(_options.DemoPreAuthorizedClientAppIds, out var demoClientAppIds, out var badDemoClientAppId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.DemoPreAuthorizedClientAppIdInvalid,
                $"EntraAppRegOptions:DemoPreAuthorizedClientAppIds contains '{badDemoClientAppId}', which is not an " +
                "application (client) id GUID. Fix the Worker setting (Bicep demoPreAuthorizedClientAppIds); nothing was " +
                "written to Entra.",
                cancellationToken).ConfigureAwait(false);
        }
        if (demoClientAppIds.Count > 0)
        {
            DataverseEnvironmentRegistrySnapshot? registryRow;
            try
            {
                registryRow = await _registry.LookupByEnvironmentIdAsync(run.EnvironmentId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex,
                    "H3 run {RunId} customer {CustomerId}: registry row {EnvironmentId} could not be read to decide the " +
                    "Demo-only clients; refusing (Resumable), nothing written to Entra",
                    run.RunId, envelope.CustomerId, run.EnvironmentId);
                var detail = ex.Message.Length > 300 ? ex.Message[..300] + "..." : ex.Message;
                return await FailAsync(run, etag, FailureClass.Resumable,
                    EntraAppRegRejectionCodes.RegistryEnvironmentTypeUnavailable,
                    $"Could not read registry row '{run.EnvironmentId}' to tell whether the stamp is Demo " +
                    $"({ex.GetType().Name}: {detail}); nothing was written to Entra. Fix the cause (the Worker identity's " +
                    "access to the registry, or the row itself), then resume.",
                    cancellationToken).ConfigureAwait(false);
            }

            // The Demo-only clients are single-tenant Spaarke apps: only a Spaarke-tenant stamp (Model 1) whose
            // registry row names this customer AND this tenant can carry them.
            var isDemo = registryRow is not null
                && string.Equals(registryRow.CustomerId, envelope.CustomerId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(registryRow.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(_options.SpaarkeTenantId)
                && string.Equals(tenantId, _options.SpaarkeTenantId, StringComparison.OrdinalIgnoreCase)
                && registryRow.IsActiveDemo;
            if (isDemo)
            {
                preAuthorizedClientAppIds = [.. preAuthorizedClientAppIds.Union(demoClientAppIds, StringComparer.Ordinal)];
            }
            _logger.LogInformation(
                "H3 run {RunId} customer {CustomerId}: registry row {EnvironmentId} found={RowFound} customerMatch={CustomerMatch} " +
                "tenantMatch={TenantMatch} spaarkeTenant={IsSpaarkeTenant} type={EnvironmentType} active={IsActive} " +
                "-> Demo-only clients {Decision} ({Count})",
                run.RunId, envelope.CustomerId, run.EnvironmentId, registryRow is not null,
                registryRow is not null && string.Equals(registryRow.CustomerId, envelope.CustomerId, StringComparison.OrdinalIgnoreCase),
                registryRow is not null && string.Equals(registryRow.TenantId, tenantId, StringComparison.OrdinalIgnoreCase),
                !string.IsNullOrWhiteSpace(_options.SpaarkeTenantId)
                    && string.Equals(tenantId, _options.SpaarkeTenantId, StringComparison.OrdinalIgnoreCase),
                registryRow?.EnvironmentType, registryRow?.IsActive,
                isDemo ? "pre-authorized" : "left out", demoClientAppIds.Count);
        }

        var provisionResult = await HandlePerCustomerProvisionAsync(
            run, etag, envelope, tenantId, keyVaultName, run.InterStepState.MiObjectId!,
            ToSpaRedirectUris(normalizedDataverseUrl), preAuthorizedClientAppIds, cancellationToken)
            .ConfigureAwait(false);
        if (provisionResult.Failure is not null)
        {
            return provisionResult.Failure;
        }
        EntraAppRegOutputs outputs = provisionResult.Outputs!;
        IReadOnlyList<PendingKvSecretWrite> pendingKvWrites = provisionResult.PendingKvWrites!;

        // (6) Structural outputs guard — reject any incomplete output payload.
        if (string.IsNullOrWhiteSpace(outputs.BffAppRegId) || string.IsNullOrWhiteSpace(outputs.BffClientSecretKvUri))
        {
            var diagnostic =
                "Entra app-reg provisioning returned incomplete outputs — one of BffAppRegId / " +
                "BffClientSecretKvUri is blank.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.ProvisioningOutputsIncomplete, diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        // (7) ADR-028 cleartext-secret-leak guard — the KV URI ref MUST start
        // with '@Microsoft.KeyVault('; anything else that looks secret-shaped
        // is a data-leak (Quarantine-required).
        if (IsCleartextSecretPattern(outputs.BffClientSecretKvUri))
        {
            var diagnostic =
                "Entra app-reg provisioning returned a client-secret-shaped value where a KV URI " +
                "reference was expected — ADR-028 MUST rule violation. Refusing to persist to Cosmos.";
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                EntraAppRegRejectionCodes.CleartextSecretLeak, diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        // (8) S2S-forbidden structural guard — MUST NOT re-introduce Dataverse
        // S2S app-reg per r3 task 060.
        if (!string.IsNullOrWhiteSpace(run.InterStepState.S2SAppRegId))
        {
            var diagnostic =
                $"ProvisioningRun.interStepState.s2sAppRegId is populated ('{run.InterStepState.S2SAppRegId}') — " +
                "spec MUST rule violation (r3 task 060 dropped the Dataverse S2S app-reg). Refusing to advance.";
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                EntraAppRegRejectionCodes.S2SAppRegForbidden, diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        // (9) Admin-consent verification (REAL — GraphAdminConsentVerifier).
        AdminConsentVerificationResult consentResult;
        try
        {
            consentResult = await _consentVerifier.VerifyAsync(
                outputs.BffAppRegId, tenantId, _options.ExpectedDelegatedScopeCount, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H3 admin-consent verifier threw unexpected exception: runId={RunId} customerId={CustomerId} bffAppRegId={BffAppRegId}",
                envelope.RunId, envelope.CustomerId, outputs.BffAppRegId);
            var diagnostic =
                $"Admin-consent verifier infrastructure error: {ex.GetType().Name}: {ex.Message}. " +
                $"App-registration reference is valid (bffAppRegId={outputs.BffAppRegId}); only consent " +
                "verification failed. Resumable.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.ProvisioningFailed, diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        // (10) DS-4 §3 BINDING ORDER: KV writes commit ONLY after Verified —
        // never before. An empty pendingKvWrites is a legitimate no-op outcome
        // (e.g., secret-free identity mode skipped the BFF-API-ClientSecret
        // mint per ADR-028 A4, and any given run's staged writes may be zero).
        if (consentResult is AdminConsentVerificationResult.Verified && pendingKvWrites.Count > 0)
        {
            var commitDiagnostic = await _provisioner.CommitPendingSecretsAsync(pendingKvWrites, cancellationToken)
                .ConfigureAwait(false);
            if (commitDiagnostic is not null)
            {
                var diagnostic =
                    $"Deferred KV-secret commit failed AFTER consent was verified: {commitDiagnostic}. " +
                    "App-reg + consent are both real; KV state is now ambiguous (some/none of ClientId/" +
                    "Audience/ClientSecret may be written) — QuarantineRequired per §4C.";
                return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                    EntraAppRegRejectionCodes.ProvisioningFailed, diagnostic, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        stopwatch.Stop();
        _logger.LogInformation(
            "H3 Entra app-reg provisioning succeeded: runId={RunId} customerId={CustomerId} " +
            "tenancyModel={TenancyModel} bffAppRegId={BffAppRegId} adminConsent={ConsentState} durationMs={DurationMs}",
            envelope.RunId, envelope.CustomerId, tenancyModel, outputs.BffAppRegId,
            consentResult.GetType().Name, stopwatch.ElapsedMilliseconds);

        return await MarkAdvanceAsync(run, etag, idempotencyKey, outputs, envelope,
            consentResult, cancellationToken).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Per-customer app-reg provisioning (both models per D-13, task 222).
    // Task 223 (D-12, 2026-09-29): renamed from HandleModel2Async — the method
    // is the SOLE per-customer creation path in both tenancy models; the
    // "Model 2" name was a T222 hold-over that Item 2 explicitly closes.
    // ---------------------------------------------------------------------

    private async Task<(HandlerResult? Failure, EntraAppRegOutputs? Outputs, IReadOnlyList<PendingKvSecretWrite>? PendingKvWrites)>
        HandlePerCustomerProvisionAsync(
            ProvisioningRun run, string etag, HandlerEnvelope envelope,
            string tenantId, string keyVaultName, string uamiPrincipalId,
            IReadOnlyList<string> spaRedirectUris, IReadOnlyList<string> preAuthorizedClientAppIds,
            CancellationToken cancellationToken)
    {
        EntraAppRegOutcome outcome;
        try
        {
            var request = new EntraAppRegRequest(
                CustomerId: envelope.CustomerId,
                TenantId: tenantId,
                VaultName: keyVaultName,
                UamiPrincipalId: uamiPrincipalId,
                Profile: run.Profile ?? string.Empty,
                // Bucket B HIGH#3 SESSION 18 (customer-provisioning-orchestration-r1
                // adversarial verify workflow wepdcb8we): EVERY newly-provisioned
                // environment is secret-free per .claude/constraints/provisioning.md
                // § KV credential lifecycle rule 1 + ADR-028 A4 + auth-v4 task 033
                // (2026-08-24) — BFF-API-ClientSecret is GONE, never re-introduce.
                // Post-task-222/D-13 this call fires for BOTH tenancy models
                // (Model 1 Spaarke-tenant per-customer stamps + Model 2
                // customer-tenant per-customer stamps — see H3EntraAppRegHandler.cs
                // TASK 222 REWRITE + D-13-per-customer-bff-app-registration.md);
                // both are newly-provisioned per-customer stamps so both are
                // secret-free by construction, no per-profile enumeration
                // required. We pass true EXPLICITLY here — even though it is the
                // DTO default — because (a) the intent is load-bearing enough to
                // be visible at the call site, and (b) if the DTO default ever
                // changes, this call site continues to request the correct
                // behavior. If a future non-secret-free profile is introduced,
                // THIS is the line that decides — opt-in with `false` after
                // documenting the exception path.
                RequireSecretFreeIdentity: true,
                SpaRedirectUris: spaRedirectUris,
                PreAuthorizedClientAppIds: preAuthorizedClientAppIds);
            outcome = await _provisioner.ProvisionAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (CrossTenantFicRefusedException ex)
        {
            // A42 / SF-5: the tenancy guard fired — a cross-tenant
            // (app-reg, UAMI) FIC pair was refused BEFORE creation. Distinct
            // rejection code so operators/reconcilers route it without
            // string-matching (vs. discovering it weeks later at the
            // customer's first OBO as an opaque AADSTS error). Resumable:
            // operator corrects the run's tenant/profile configuration.
            _logger.LogError(ex,
                "H3 cross-tenant FIC REFUSED: runId={RunId} customerId={CustomerId} " +
                "appRegTenantId={AppRegTenantId} uamiTenantId={UamiTenantId} profile={Profile}",
                envelope.RunId, envelope.CustomerId,
                ex.AppRegistrationTenantId, ex.UamiTenantId, ex.Profile);
            return (await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.CrossTenantFicRefused, ex.Message, cancellationToken)
                .ConfigureAwait(false), null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H3 Entra app-reg provisioning infrastructure fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            var diagnostic =
                $"Entra app-reg provisioning infrastructure error: {ex.GetType().Name}: {ex.Message}. Resumable.";
            return (await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.ProvisioningFailed, diagnostic, cancellationToken).ConfigureAwait(false), null, null);
        }

        if (outcome is EntraAppRegOutcome.Failure runnerFailure)
        {
            return (await FailAsync(run, etag, FailureClass.Resumable,
                EntraAppRegRejectionCodes.ProvisioningFailed, runnerFailure.Diagnostic, cancellationToken)
                .ConfigureAwait(false), null, null);
        }

        var outputs = ((EntraAppRegOutcome.Success)outcome).Outputs;
        return (null, outputs, outputs.PendingKvWrites);
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    // Task 223 (D-12, 2026-09-29): IsRecognizedTenancyModel helper DELETED — replaced by
    // Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.TryParse at the handler edge
    // (see the (1) I6 ENFORCEMENT block above). The rejection code EntraAppRegRejectionCodes.
    // MissingOrInvalidTenancyModel is unchanged (external contract preserved). Do NOT reintroduce
    // a local recognizer — the shared parser owns this decision.

    /// <summary>
    /// T240a: the SPA redirect URI for a Dataverse environment URL in <c>DataverseEnvironmentUrlRule</c>'s canonical
    /// form (<c>https://{host}/</c>) — the origin without the trailing slash, exactly what the code pages send as
    /// <c>window.location.origin</c>.
    /// </summary>
    internal static string ToSpaRedirectUri(string normalizedDataverseUrl) => normalizedDataverseUrl.TrimEnd('/');

    /// <summary>
    /// #3691 (ISS-066): the two MSAL redirect pages (Dataverse web resources shipped in SpaarkeMaster) that @spaarke/auth
    /// uses inside Dataverse instead of the org root, which Dynamics navigates to /main.aspx, dropping the sign-in
    /// response: the passive page for msal-browser 3.x/4.x and the redirect-bridge page for 5.x
    /// (src/client/shared/Spaarke.Auth/src/redirectPage.ts holds the same two names).
    /// </summary>
    internal static readonly IReadOnlyList<string> RedirectWebResources = ["sprk_authredirect.html", "sprk_authbridge.html"];

    /// <summary>
    /// T240a + #3691: every SPA redirect URI the app needs for this Dataverse environment: the origin (kept for pages
    /// built before #3691 and for an explicit origin) and each redirect page under <c>/WebResources/</c>.
    /// </summary>
    internal static IReadOnlyList<string> ToSpaRedirectUris(string normalizedDataverseUrl)
    {
        var origin = ToSpaRedirectUri(normalizedDataverseUrl);
        return [origin, .. RedirectWebResources.Select(page => $"{origin}/WebResources/{page}")];
    }

    /// <summary>
    /// T240a: validates the configured pre-authorized client ids — each must be a GUID — and returns them in canonical
    /// form (lowercase, hyphenated), de-duplicated, in configuration order. Blank entries are refused like any other
    /// non-GUID: an empty slot is configuration drift, not "no client".
    /// </summary>
    internal static bool TryNormalizeClientAppIds(
        IEnumerable<string>? configured, out IReadOnlyList<string> normalized, out string? invalid)
    {
        var result = new List<string>();
        foreach (var raw in configured ?? [])
        {
            if (!Guid.TryParse(raw, out var id) || id == Guid.Empty)
            {
                normalized = [];
                invalid = raw ?? string.Empty;
                return false;
            }
            var canonical = id.ToString("D");
            if (!result.Contains(canonical, StringComparer.Ordinal))
            {
                result.Add(canonical);
            }
        }
        normalized = result;
        invalid = null;
        return true;
    }

    /// <summary>
    /// Computes the deterministic H3 idempotency key:
    /// <c>appreg-{customerId}-{tenantId}</c>.
    /// </summary>
    internal static string BuildIdempotencyKey(string customerId, string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        return $"appreg-{customerId}-{tenantId}";
    }

    /// <summary>
    /// Detects candidate cleartext-secret patterns in the given value. Any
    /// value that BEGINS with <c>@Microsoft.KeyVault(</c> is treated as a KV
    /// URI reference literal (safe) and short-circuits to <c>false</c>.
    /// </summary>
    internal static bool IsCleartextSecretPattern(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.StartsWith("@Microsoft.KeyVault(", StringComparison.Ordinal)) return false;

        foreach (var pattern in CleartextSecretPatterns)
        {
            try
            {
                if (pattern.IsMatch(value)) return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryGetNonEmpty(
        IDictionary<string, string> parameters,
        string key,
        out string value)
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
        ProvisioningRun run,
        string etag,
        FailureClass failureClass,
        string rejectionCode,
        string diagnostic,
        CancellationToken cancellationToken)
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

        run.RecordFailureGate($"h3-{rejectionCode}", HandlerIdentifier);

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H3 failure state write LOST optimistic-concurrency race: " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H3 failure state write raced with row delete: runId={RunId} customerId={CustomerId}",
                run.RunId, run.CustomerId);
        }

        return new HandlerResult.Failure(failureClass, rejectionCode, diagnostic);
    }

    private async Task<HandlerResult> MarkAdvanceAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        EntraAppRegOutputs outputs,
        HandlerEnvelope envelope,
        AdminConsentVerificationResult consentResult,
        CancellationToken cancellationToken)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var startedAt = completedAt - TimeSpan.FromMilliseconds(1);

        // Write bffAppRegId regardless of consent state — H4/H10 need it
        // whether consent is Verified now or pending.
        run.InterStepState.BffAppRegId = outputs.BffAppRegId;

        // A42 / SF-8: when the FIC's creation-time result is the script
        // exit-2 equivalent (persisted + structurally re-GET-verified, but
        // NOT exchange-verified — the NORMAL L2 outcome, GOTCHA 2), record
        // the pending marker so the run report distinguishes
        // "persisted-verified" from "exchange-verified" and H13/T4 discharges
        // the REAL post-App-Service exchange verification. Exit-2 is NEVER
        // terminal success. Written on both consent paths (Pending +
        // Verified) — the FIC's verification debt is independent of the
        // admin-consent gate.
        if (outputs.FicVerification == FicVerificationState.PendingPostAppServiceVerification)
        {
            run.InterStepState.FicPendingPostAppServiceVerification = true;
        }

        run.ErrorDetail = null;

        if (consentResult is AdminConsentVerificationResult.Pending pending)
        {
            run.Status = RunStatus.WaitingOnGate;
            run.CurrentPhase = HandlerIdentifier;
            run.GateStates[EntraAppRegGates.AdminConsent] = new GateEntry
            {
                Status = GateState.Pending,
                VerifierHandler = HandlerIdentifier,
                Evidence = pending.Evidence,
            };

            _logger.LogInformation(
                "H3 admin-consent Pending — run transitioned to WaitingOnGate: " +
                "runId={RunId} customerId={CustomerId} bffAppRegId={BffAppRegId} " +
                "granted={GrantedCount}/{ExpectedCount}",
                run.RunId, run.CustomerId, outputs.BffAppRegId,
                pending.GrantedCount, pending.ExpectedCount);

            var pendingReplace = await _repository.ReplaceRunAsync(run, etag, cancellationToken)
                .ConfigureAwait(false);
            return HandlePendingReplace(pendingReplace, run, idempotencyKey);
        }

        // Verified — H3 completed its full job. BFF-API-ClientId / BFF-API-Audience were committed to
        // the customer vault by the provisioner above (manifest value_source: written-by-h3), so H3
        // hands nothing on through run.Parameters.Secrets. Task 245a removed those writes: they fed
        // H4's resolver, but H4 runs BEFORE H3 (H3 needs H4's vault RBAC bootstrap) and so could never
        // see them — every real run deadlocked at H4.
        var verified = (AdminConsentVerificationResult.Verified)consentResult;

        run.MarkPhaseSucceeded(HandlerIdentifier);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.GateStates[EntraAppRegGates.AdminConsent] = new GateEntry
        {
            Status = GateState.Verified,
            VerifiedAt = completedAt,
            VerifierHandler = HandlerIdentifier,
            Evidence = verified.Evidence,
        };

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H3 success state write LOST optimistic-concurrency race: " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: EntraAppRegRejectionCodes.ConcurrentWriteConflict,
                Diagnostic: $"Concurrent write advanced run '{run.RunId}' between H3 read + write. " +
                             $"Winning status: {conflict.Current.Run.Status}. Resume will re-run H3.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H3 success state write raced with row delete: runId={RunId} customerId={CustomerId}",
                run.RunId, run.CustomerId);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: EntraAppRegRejectionCodes.RunDeletedDuringProvisioning,
                Diagnostic: $"ProvisioningRun '{run.RunId}' was deleted while H3 was in flight.");
        }

        return new HandlerResult.Success(idempotencyKey);
    }

    private HandlerResult HandlePendingReplace(
        ReplaceRunResult replace,
        ProvisioningRun run,
        string idempotencyKey)
    {
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H3 WaitingOnGate write LOST optimistic-concurrency race: " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: EntraAppRegRejectionCodes.ConcurrentWriteConflict,
                Diagnostic: $"Concurrent write advanced run '{run.RunId}' between H3 read + WaitingOnGate write. " +
                             $"Winning status: {conflict.Current.Run.Status}. Resume will re-run H3.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: EntraAppRegRejectionCodes.RunDeletedDuringProvisioning,
                Diagnostic: $"ProvisioningRun '{run.RunId}' was deleted while H3 was writing WaitingOnGate.");
        }

        return new HandlerResult.Success(idempotencyKey);
    }
}
