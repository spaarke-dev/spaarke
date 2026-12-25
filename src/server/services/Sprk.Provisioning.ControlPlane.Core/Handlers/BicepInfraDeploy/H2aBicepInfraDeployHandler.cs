// -----------------------------------------------------------------------------
// H2aBicepInfraDeployHandler.cs
//
// L2 CONTROL-PLANE H2a Bicep infra-deploy handler (task 044, wave C4).
//
// PURPOSE:
//   Provisions the per-customer Azure stamp by deploying the CI-precompiled
//   customer.bicep ARM template (task 123 — Azure.ResourceManager, no shell).
//   Redis is per-customer in both models since D-12 (2026-09-28).
//
// SPEC / DESIGN references:
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-04 (H2a):
//       15 resources per §7.2 deploy to expected names per §7.1; drift
//       detection surfaces manual edits BEFORE apply.
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-33 (T1):
//       App Service keyVaultReferenceIdentity == UAMI resource id on BOTH
//       prod + staging slots. Handler asserts post-deploy; fails with
//       distinct rejection code (trap-T1-keyvault-reference-identity-mismatch)
//       otherwise.
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-34 (upgrade
//       mode): if run parameter `provisionedOn` is non-null, run an ARM
//       what-if first; default REJECT on drift + write drift report at
//       runNotes/drift-{customerId}-{timestamp}.md.
//   - projects/customer-provisioning-orchestration-r1/design.md §4.1a Model 1
//       vs Model 2: TenancyModel drives stack selection.
//   - projects/customer-provisioning-orchestration-r1/design.md §4C rollback:
//       Bicep partial-fail is Quarantine-required (orphaned resources).
//   - ADR-020: openai.bicep model deployments MUST be pinned to specific
//       versions; H2a checks the resolved template (ArmTemplateInspector).
//   - ADR-027: subscription-per-customer isolation; H2a deploys to the target
//       subscription only.
//   - ADR-032: SignalR feature-gated via the `SignalREnabled` parameter — the
//       resource deploys only when true; both code paths compile + register.
//   - ADR-036: handler is fire-and-forget via Service Bus (10–20 min Bicep
//       runs off-thread per spec.md FR-22 / R20).
//
// ROLLBACK CLASSIFICATION (§4C mapping — declared at code level):
//   ┌─────────────────────────────────────┬───────────────────────────┐
//   │ Failure mode                        │ §4C class                 │
//   ├─────────────────────────────────────┼───────────────────────────┤
//   │ Missing tenantId / subscriptionId   │ Resumable                 │
//   │ (§4D I1 + structural)               │ (external precondition —  │
//   │                                     │ operator fixes params +   │
//   │                                     │ resumes)                  │
//   │ ARM template unresolvable / corrupt │ Resumable (nothing        │
//   │ (task 245b)                         │ deployed yet)             │
//   │ Run not found in Cosmos partition   │ Resumable                 │
//   │ Model deployment unpinned (ADR-020) │ QuarantineRequired        │
//   │ Upgrade-mode drift detected         │ QuarantineRequired        │
//   │ (§14A.5 default Option B)           │ (accept-and-apply would   │
//   │                                     │ overwrite intended state) │
//   │ Bicep deploy failed (partial state) │ QuarantineRequired        │
//   │ (design.md §4C example — 12 of 16   │ (orphaned resources —     │
//   │ resources deployed then fail)       │ operator repair or        │
//   │                                     │ Decommission-Customer.ps1)│
//   │ T1 trap post-condition mismatch     │ QuarantineRequired        │
//   │ (keyVaultReferenceIdentity ≠ UAMI)  │ (partial deploy — Bicep   │
//   │                                     │ succeeded but PATCH step  │
//   │                                     │ missing → downstream BFF  │
//   │                                     │ boots with null KV refs)  │
//   │ App settings (steps 6.2, 9.5): an   │                           │
//   │ upgrade keeps the existing ones     │                           │
//   │  cannot be read                     │ Resumable                 │
//   │  one held at the run's first read   │ QuarantineRequired (names │
//   │  is gone                            │ listed)                   │
//   │  one Direct message setting without │ QuarantineRequired        │
//   │  the other, or the slots differ     │ (nothing deployed)        │
//   │  staging slot not given production's│ Resumable (H2a re-runs    │
//   │  pair after the deploy (step 10.5)  │ and converges)            │
//   │ Concurrent Cosmos writer conflict   │ Resumable                 │
//   │ Run row deleted mid-flight          │ Resumable                 │
//   └─────────────────────────────────────┴───────────────────────────┘
//
// IDEMPOTENCY (3-level per ADR-004 / design.md §4.1):
//   Level 1 (Service Bus MessageId dedup): the H0 chain / future reconciler
//           computes deterministic MessageId per (HandlerId, RunId, CustomerId,
//           paramHash); SB duplicate-detection collapses re-enqueues.
//   Level 2 (Redis dispatch idempotency): applied by the dispatcher before the
//           handler runs (DispatchModule / DispatchIdempotencyService, task 105),
//           not inside this handler.
//   Level 3 (handler body durable dedup): this handler scans
//           ProvisioningRun.CompletedPhases for (Phase=="H2a",
//           IdempotencyKey==infra-{customerId}-{bicepVer}). Match ⇒ Success
//           no-op. bicepVer is the content version of the ARM template this
//           invocation resolved (task 245b — ArtifactVersion of the downloaded
//           bytes; same template ⇒ same key) — NOT an attempt counter.
//
// DOWNSTREAM ENQUEUE (Wave C4 note):
//   H2a does NOT enqueue a specific successor (unlike H0 which explicitly
//   chains H0.5). The downstream DAG per design.md §4.1 branches 3-way from
//   H2a (H2b indexes / H4 KV / H5 dv-env). The wave-C5 reconciler owns the
//   fan-out; for wave C4 this handler mutates Cosmos state (CurrentPhase +
//   CompletedPhases + InterStepState) and returns Success, letting the
//   reconciler decide which handler(s) to dispatch next based on the
//   Cosmos state.
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H2aBicepInfraDeployHandler : IProvisioningHandler
{
    /// <summary>Handler identifier — matches design.md § 4.1 catalog verbatim.</summary>
    public const string HandlerIdentifier = HandlerIds.H2a;

    /// <summary>Non-secret parameter key carrying the Entra tenant id (§4D I1).</summary>
    public const string TenantIdParameterKey = "tenantId";

    /// <summary>Non-secret parameter key carrying the target subscription id (ADR-027 D4).</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    /// <summary>Non-secret parameter key carrying the target Azure region. Defaults to <c>westus2</c> when absent.</summary>
    public const string LocationParameterKey = "location";

    /// <summary>
    /// ISH-08 (customer-provisioning-orchestration-r1 Wave 5 punchlist,
    /// 2026-08-27): non-secret parameter key carrying the Azure OpenAI region
    /// override. When populated, this value overrides customer.bicep's
    /// <c>openAiLocation</c> parameter default (currently <c>westus3</c>).
    /// When absent, the Bicep parameter default wins — bit-identical to
    /// pre-ISH-08 behavior. The intake schema's <c>openAiRegion</c> field
    /// flows into this key via the skill Step 2 body-construction map.
    /// </summary>
    public const string OpenAiLocationParameterKey = "openAiLocation";

    /// <summary>Non-secret parameter key carrying the SignalR feature flag (ADR-032). Defaults to <c>false</c> when absent.</summary>
    public const string SignalREnabledParameterKey = "signalrEnabled";

    /// <summary>
    /// Non-secret parameter key carrying the eBilling opt-in (#2232 / #1915) — validated by
    /// <see cref="Sprk.Provisioning.ControlPlane.Core.Models.EbillingIntakeRule"/> (the rule POST /api/runs applied) and
    /// sent as customer.bicep's <c>deployEbilling</c>. Absent = <c>false</c>.
    /// </summary>
    public const string EbillingEnabledParameterKey = "ebillingEnabled";

    /// <summary>
    /// Non-secret parameter key carrying an ISO-8601 timestamp for
    /// <c>sprk_dataverseenvironment.sprk_provisionedon</c>. When present +
    /// non-empty, H2a runs in upgrade mode (spec.md FR-34 / design.md §14A.5).
    /// The upstream handler (or L2 endpoint) is responsible for populating
    /// this from the registry lookup — H2a stays Dataverse-client-free for
    /// wave C4.
    /// </summary>
    public const string ProvisionedOnParameterKey = "provisionedOn";

    /// <summary>Default target Azure region when the parameter is absent (parity with <c>customer.bicep</c>).</summary>
    private const string DefaultLocation = "westus2";

    private readonly IProvisioningRunRepository _repository;
    private readonly IBicepDeployRunner _runner;
    private readonly IArmKeyVaultRefProbe _armProbe;
    private readonly IUpgradeDriftDetector _driftDetector;
    private readonly ArmTemplateInspector _templateInspector;
    private readonly IResourceNameAvailabilityProbe _nameAvailabilityProbe;
    private readonly IAppServiceSettingsReader _settingsReader;
    private readonly IAppServiceSettingsWriter _settingsWriter;
    private readonly BicepInfraDeployOptions _options;
    private readonly ILogger<H2aBicepInfraDeployHandler> _logger;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    /// <summary>
    /// Constructs the H2a Bicep-infra-deploy handler. All collaborators are
    /// interface-abstracted so unit tests can substitute stubs for each seam.
    /// </summary>
    public H2aBicepInfraDeployHandler(
        IProvisioningRunRepository repository,
        IBicepDeployRunner runner,
        IArmKeyVaultRefProbe armProbe,
        IUpgradeDriftDetector driftDetector,
        ArmTemplateInspector templateInspector,
        IResourceNameAvailabilityProbe nameAvailabilityProbe,
        IAppServiceSettingsReader settingsReader,
        IAppServiceSettingsWriter settingsWriter,
        IOptions<BicepInfraDeployOptions> options,
        ILogger<H2aBicepInfraDeployHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(armProbe);
        ArgumentNullException.ThrowIfNull(driftDetector);
        ArgumentNullException.ThrowIfNull(templateInspector);
        ArgumentNullException.ThrowIfNull(nameAvailabilityProbe);
        ArgumentNullException.ThrowIfNull(settingsReader);
        ArgumentNullException.ThrowIfNull(settingsWriter);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _runner = runner;
        _armProbe = armProbe;
        _driftDetector = driftDetector;
        _templateInspector = templateInspector;
        _nameAvailabilityProbe = nameAvailabilityProbe;
        _settingsReader = settingsReader;
        _settingsWriter = settingsWriter;
        _options = options.Value;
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
            // Defensive: the reconciler routes by HandlerId string match. A
            // mismatch here means a dispatch bug — fail loud rather than
            // silently mis-executing (parity with H0PreflightHandler).
            throw new InvalidOperationException(
                $"H2aBicepInfraDeployHandler invoked with mismatched HandlerId '{envelope.HandlerId}' " +
                $"(expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation(
            "H2a Bicep infra-deploy starting: runId={RunId} customerId={CustomerId}",
            envelope.RunId, envelope.CustomerId);

        // (1) Load the ProvisioningRun. §4D I3: partition-key predicate
        // required by construction (repository shape enforces it).
        var read = await _repository.ReadRunAsync(
            envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            _logger.LogWarning(
                "H2a aborted — ProvisioningRun not found: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: BicepDeployRejectionCodes.RunNotFound,
                Diagnostic: $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }

        var run = read.Run;
        var etag = read.ETag;
        var parameters = run.Parameters.NonSecret;

        // (2) §4D I1 tenant guard — H2a MUST NOT fall back to a default tenant.
        if (!TryGetNonEmpty(parameters, TenantIdParameterKey, out var tenantId))
        {
            var diagnostic =
                "Run parameter 'tenantId' is required by H2a (§4D I1 no-hardcoded-tenant). " +
                "Upstream handler (H0.5 for Model 2, L2 endpoint for Model 1) MUST populate this before H2a dispatches.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                BicepDeployRejectionCodes.MissingTenantId, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (3) Subscription-id guard (ADR-027 D4 — deploy to customer sub, never platform).
        if (!TryGetNonEmpty(parameters, SubscriptionIdParameterKey, out var subscriptionId))
        {
            var diagnostic =
                "Run parameter 'subscriptionId' is required by H2a (ADR-027 D4 — subscription-per-customer). " +
                "H1 subscription-readiness handler MUST populate this before H2a dispatches.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                BicepDeployRejectionCodes.MissingSubscriptionId, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (4) EXEC-04 (pre-dispatch audit 2026-08-27, Wave 2 remediation) +
        //     Task 223 (D-12, 2026-09-29): parse-or-reject at H2a's edge — null /
        //     whitespace / wrong-case / unknown all fail here with the same
        //     rejection code, before any template resolution or Azure API call.
        //     A silent fallback to a default template is a tenancy-invariant
        //     violation (§4D I1 no-silent-default).
        if (!Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.TryParse(run.TenancyModel, out var tenancyModel))
        {
            var diagnostic =
                $"ProvisioningRun.TenancyModel '{run.TenancyModel ?? "(null)"}' is not a recognized TenancyModel " +
                $"for customerId '{envelope.CustomerId}'. H2a MUST NOT silently default to a template — upstream " +
                "(intake schema + L2 CreateRun endpoint) MUST populate TenancyModel with one of: " +
                $"{Sprk.Provisioning.ControlPlane.Core.Models.TenancyModelParser.FormatExpectedValues()} before H2a dispatches.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                BicepDeployRejectionCodes.MissingTenancyModel, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (4.4) Task 245b: H2a deploys the stamp ONCE per run. A message for an H2a that already completed
        //       in this run is a duplicate delivery (ADR-004 at-least-once) — a no-op, with no template
        //       resolution at all: re-resolving the mutable "latest" pointer could fail on a blob outage (and
        //       fail a run that has already moved on) or name a newer template and redeploy mid-run, after
        //       downstream handlers consumed H2a's outputs and without the upgrade what-if. A newer template
        //       reaches an existing stamp through an upgrade run (provisionedOn set → drift check first).
        var completedH2a = run.CompletedPhases.LastOrDefault(cp =>
            string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal));
        if (completedH2a is not null)
        {
            _logger.LogInformation(
                "H2a idempotent no-op (already completed in this run): runId={RunId} idempotencyKey={IdempotencyKey}",
                envelope.RunId, completedH2a.IdempotencyKey);
            return new HandlerResult.Success(completedH2a.IdempotencyKey);
        }

        // (4.5) Task 245b: resolve the ARM template ONCE. Its content version is the idempotency
        //       key's bicepVer (formerly a run parameter nothing wrote — every real run stopped here),
        //       and the inspector, the upgrade what-if and the deploy all use these same bytes.
        ResolvedArmTemplate template;
        try
        {
            template = await _runner.ResolveTemplateAsync(tenancyModel, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H2a ARM template resolution failed: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            var diagnostic =
                $"Could not resolve the ARM template for tenancy model '{tenancyModel}': {ex.GetType().Name}: {ex.Message}. " +
                "H2a deploys the CI-published artifact named by BicepInfraDeployOptions:ArmManifestBlobName in " +
                "BicepInfraDeployOptions:ProvisioningArtifactsContainerUri (publish-provisioning-arm-artifacts.yml). " +
                "Nothing has been deployed; fix the artifact or the L2 identity's blob read access, then resume.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                BicepDeployRejectionCodes.ArmTemplateUnavailable, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (5) The key names the template content deployed (a duplicate delivery returned at 4.4).
        var idempotencyKey = BuildIdempotencyKey(envelope.CustomerId, template.Version);

        // (6) Assemble the deploy request from run parameters + tenancy model.
        var environmentName = IntakeParameterCatalog.ResolveEnvironmentName(parameters);
        var location = TryGetNonEmpty(parameters, LocationParameterKey, out var loc)
            ? loc
            : DefaultLocation;
        var signalrEnabled = TryGetNonEmpty(parameters, SignalREnabledParameterKey, out var signalRaw)
            && bool.TryParse(signalRaw, out var signalParsed)
            && signalParsed;
        // eBilling opt-in (#2232 / #1915) — the rule POST /api/runs applied, re-checked here as defence in depth (a run
        // stored before the rule existed, or a Model 2 run): refused before anything is deployed. A run's parameters
        // are fixed once stored, so resuming cannot clear this — the diagnostic says to cancel and start a new run
        // (FailureClass has no Terminal member; Resumable + that wording is the fixed-intake idiom).
        if (Sprk.Provisioning.ControlPlane.Core.Models.EbillingIntakeRule.Validate(run.TenancyModel, parameters)
            is Sprk.Provisioning.ControlPlane.Core.Models.EbillingIntakeOutcome.Invalid ebillingInvalid)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, ebillingInvalid.RejectionCode,
                $"Run parameter '{EbillingEnabledParameterKey}': {ebillingInvalid.Diagnostic} Nothing has been deployed. " +
                "A run's parameters are fixed once it is created, so resuming this run fails the same way: cancel this " +
                "run and start a new one with a corrected value.",
                cancellationToken).ConfigureAwait(false);
        }
        var ebillingSent = TryGetNonEmpty(parameters, EbillingEnabledParameterKey, out var ebillingRaw);
        var ebillingEnabled = ebillingSent && string.Equals(ebillingRaw, "true", StringComparison.Ordinal);

        // (6.1) eBilling on a run against an existing stamp: an absent ebillingEnabled deploys deployEbilling=false, while the
        //       redeploy keeps the app settings that turn eBilling on — neither on nor off. When the stamp already has its Content Understanding account, the operator must say which they
        //       mean. An explicit 'false' proceeds: H4b then writes the eBilling switches as false. Checked before any deploy;
        //       an ARM fault fails closed.
        //       Model 1 only: EbillingIntakeRule refuses ebillingEnabled on a Model 2 stamp, which can never have the
        //       account, so a Model 2 run makes no ARM lookup.
        var isRunAgainstExistingStamp = TryGetNonEmpty(parameters, ProvisionedOnParameterKey, out _)
            || TryGetNonEmpty(parameters, IntakeParameterCatalog.UpgradeOfProvisionedOn, out _);
        if (tenancyModel == Sprk.Provisioning.ControlPlane.Core.Models.TenancyModel.Model1
            && isRunAgainstExistingStamp && !ebillingSent)
        {
            var cuAccountName = Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain.ContentUnderstandingAccount
                .Name(envelope.CustomerId, environmentName);
            var stampResourceGroup = StampResourceGroupName(envelope.CustomerId, environmentName);
            bool stampHasEbilling;
            try
            {
                stampHasEbilling = await _nameAvailabilityProbe.ExistsInResourceGroupAsync(
                        subscriptionId, stampResourceGroup,
                        new ResourceNameCheckEntry(ResourceNameKind.CognitiveServicesSubdomain, cuAccountName),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // An HTTP timeout is a TaskCanceledException while the run's token is live: an ARM fault, not a shutdown.
                _logger.LogWarning(ex,
                    "H2a eBilling upgrade check could not read ARM:runId={RunId} customerId={CustomerId} account={Account}",
                    envelope.RunId, envelope.CustomerId, cuAccountName);
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.EbillingUpgradeCheckFailed,
                    $"Could not check whether the stamp has its eBilling Content Understanding account '{cuAccountName}' " +
                    $"in resource group '{stampResourceGroup}': {ex.GetType().Name}: {ex.Message}. This run does not send " +
                    $"'{EbillingEnabledParameterKey}', and deploying without knowing could leave eBilling half on. " +
                    "Nothing has been deployed. Resume once ARM is reachable and the control-plane (L2) identity can read " +
                    $"the stamp: an HTTP 403 means it lacks Reader access on resource group '{stampResourceGroup}' " +
                    "(a stamp's Owner grant on the subscription covers it).",
                    cancellationToken).ConfigureAwait(false);
            }
            if (stampHasEbilling)
            {
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.EbillingFlagRequiredOnUpgrade,
                    $"The stamp has its eBilling Content Understanding account '{cuAccountName}' (resource group " +
                    $"'{stampResourceGroup}'), but this run does not send '{EbillingEnabledParameterKey}'. Deploying would " +
                    "send deployEbilling = false while the kept app settings leave eBilling on. Nothing has been deployed. A run's parameters are fixed once it is created: cancel this run " +
                    $"and start a new one with '{EbillingEnabledParameterKey}' = 'true' to keep eBilling, or 'false' to " +
                    "turn it off (the run then writes Ebilling__Enabled = false; no resource is removed).",
                    cancellationToken).ConfigureAwait(false);
            }
        }
        // ISH-08: optional OpenAI region override (see OpenAiLocationParameterKey doc).
        // Absence => null => Bicep parameter default (westus3) wins.
        var openAiLocation = TryGetNonEmpty(parameters, OpenAiLocationParameterKey, out var openAiLoc)
            ? openAiLoc
            : null;

        // (6.2) An upgrade keeps the existing app settings (#4645). The deploy replaces production's whole set, so everything it
        //       holds now goes along and the template joins it to its own names. No App Service yet: nothing to keep on a first setup;
        //       on a run against an existing stamp it stops H2a. A read that fails stops H2a, never "nothing". The NAMES of the run's first read are saved before anything is deployed and
        //       never replaced: when H2a runs again and one is missing, its value cannot be read any more, so it stops.
        var stampGroup = StampResourceGroupName(envelope.CustomerId, environmentName);
        var stampApp = StampAppServiceName(envelope.CustomerId, environmentName);
        var (readSettings, unreadable) = await ReadAppSettingsAsync(
            subscriptionId, stampGroup, stampApp, missingAppIsAnswer: true, envelope, cancellationToken).ConfigureAwait(false);
        if (readSettings is null)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, BicepDeployRejectionCodes.AppSettingsUnreadable,
                $"Could not read the app settings of App Service '{stampApp}' (resource group '{stampGroup}') before the redeploy: " +
                $"{unreadable}. Nothing has been deployed. Resume once the control-plane (L2) identity can read them.",
                cancellationToken).ConfigureAwait(false);
        }
        var productionSettings = readSettings.Slots.GetValueOrDefault(ArmAppServiceSettingsWriter.ProductionSlotName);
        if (productionSettings is null && isRunAgainstExistingStamp)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, BicepDeployRejectionCodes.AppServiceNotFoundOnUpgrade,
                $"This run is against an existing stamp ('{ProvisionedOnParameterKey}' or " +
                $"'{IntakeParameterCatalog.UpgradeOfProvisionedOn}' is sent), but App Service '{stampApp}' was not found in resource " +
                $"group '{stampGroup}' of subscription '{subscriptionId}', so its app settings cannot be kept. Nothing has been " +
                "deployed. Check the subscription and the environment name: a run's parameters are fixed, so when one is wrong, cancel " +
                "this run and start a new one. When the App Service was deleted, restore it, then resume this run.",
                cancellationToken).ConfigureAwait(false);
        }
        var existingSettings = productionSettings ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (KeptAppSettings.Missing(run.InterStepState.ProductionAppSettingNames, existingSettings.Keys) is { Count: > 0 } missingBefore)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired, BicepDeployRejectionCodes.AppSettingsMissing,
                KeptAppSettings.MissingDiagnostic(stampApp, missingBefore) + " Nothing was deployed by this attempt.",
                cancellationToken).ConfigureAwait(false);
        }
        // H13 refuses a key setting, and the redeploy would keep it: it is removed first, by a person, before the first read is saved.
        if (StampKeySettingCatalog.KeyBearingSettingNames(existingSettings.Select(s => (s.Key, (string?)s.Value))).ToList()
            is { Count: > 0 } keySettings)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, BicepDeployRejectionCodes.KeySettingsPresent,
                $"App Service '{stampApp}' (production) holds {keySettings.Count} app setting(s) that carry a key: " +
                $"{string.Join(", ", keySettings)}. A stamp uses no keys (owner D13), and a redeploy keeps the existing app settings. " +
                "Nothing has been saved or deployed. Remove each of them from the production and the staging slot, then resume this run: " +
                "H2a reads the app settings again, without them.",
                cancellationToken).ConfigureAwait(false);
        }
        // Blank counts as absent. Both Direct message settings: kept with the rest. Neither: H9 is the only step that writes them
        // first. Exactly one, two different pairs, or a pair on staging that production lacks: stop.
        var (directMessage, inconsistent) = DirectMessageSettings.Current(readSettings);
        if (inconsistent is not null)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BicepDeployRejectionCodes.DirectMessageSettingsInconsistent,
                $"The Direct message settings on App Service '{stampApp}' (resource group '{stampGroup}') are not in one state: " +
                $"{inconsistent}. Both are set together or not at all, the same on both slots. Nothing has been deployed. An " +
                "administrator settles it (owner OK): set both to the unit and team the environment has, or give both an empty " +
                "value, on both slots; then clear the quarantine and resume this run.",
                cancellationToken).ConfigureAwait(false);
        }
        if (run.InterStepState.ProductionAppSettingNames is null)
        {
            run.InterStepState.ProductionAppSettingNames = [.. existingSettings.Keys.Order(StringComparer.Ordinal)];
            if (await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false) is not ReplaceRunResult.Success saved)
            {
                return new HandlerResult.Failure(FailureClass.Resumable, BicepDeployRejectionCodes.ConcurrentWriteConflict,
                    "Another write advanced the run while H2a was recording the names of production's app settings. Nothing has been " +
                    "deployed; resume H2a.");
            }
            etag = saved.ETag;
        }

        var request = new BicepDeployRequest(
            CustomerId: envelope.CustomerId,
            TenantId: tenantId,
            SubscriptionId: subscriptionId,
            // EXEC-04: guarded above (step 4) — TenancyModel is a recognized value here.
            TenancyModel: run.TenancyModel,
            Template: template,
            EnvironmentName: environmentName,
            Location: location,
            SignalREnabled: signalrEnabled,
            OpenAiLocation: openAiLocation,
            EbillingEnabled: ebillingEnabled,
            ExistingAppSettings: existingSettings);

        // (7) Structural pre-flight on the resolved template — model-version pin + Key Vault
        //     reference identity. Pure JSON checks; fail fast before ARM traffic. Only Inspect is
        //     guarded: a malformed template is Resumable; the Quarantine writes below are not re-labelled.
        BicepTemplateInspectionResult inspection;
        try
        {
            inspection = _templateInspector.Inspect(request);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H2a template-inspector fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            var diagnostic =
                $"Template inspector could not read ARM template '{template.ArmJsonBlobName}': " +
                $"{ex.GetType().Name}: {ex.Message}. Re-publish the artifacts (publish-provisioning-arm-artifacts.yml) and resume.";
            return await FailAsync(run, etag, FailureClass.Resumable,
                BicepDeployRejectionCodes.BicepDeployFailed, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        {
            if (inspection.HasUnpinnedModelDeployment)
            {
                var diagnostic =
                    $"ARM template '{template.ArmJsonBlobName}' contains an unpinned OpenAI model deployment — " +
                    "violates ADR-020 (every model deployment names a pinned version; see modules/openai.bicep). " +
                    $"Reference: {inspection.UnpinnedModelReference}";
                return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                    BicepDeployRejectionCodes.ModelVersionNotPinned, diagnostic, cancellationToken).ConfigureAwait(false);
            }
            if (inspection.HasInvalidKvRefIdentity)
            {
                // HANDLER-10 (Wave 2 pre-dispatch remediation 2026-08-27) — F16 verbatim.
                var diagnostic =
                    $"ARM template '{template.ArmJsonBlobName}' contains an invalid keyVaultReferenceIdentity assignment " +
                    "(literal 'SystemAssigned') — violates ADR-028 + spec.md FR-33 T1 (Spaarke convention " +
                    "is UAMI-scoped keyVaultReferenceIdentity; SystemAssigned combined with UAMI-only " +
                    "identity silently breaks every @Microsoft.KeyVault(...) runtime resolution). " +
                    $"Reference: {inspection.KvRefIdentityReference}. Deploying would leave the App " +
                    "Service in a broken-but-Green state; QuarantineRequired.";
                return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                    BicepDeployRejectionCodes.KvRefIdentityInvalid, diagnostic, cancellationToken).ConfigureAwait(false);
            }
            if (inspection.MissingRequiredOutputs is { Count: > 0 } undeclaredOutputs)
            {
                // Task 246 (R4): checked before any ARM call — nothing has been deployed, so Resumable.
                var diagnostic =
                    $"ARM template '{template.ArmJsonBlobName}' does not declare the output(s) H2a requires: " +
                    $"{string.Join(", ", undeclaredOutputs)}. It was published before they were added. Nothing was " +
                    "deployed. Publish the current customer template (publish-provisioning-arm-artifacts.yml) and resume.";
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.TemplateOutputsMissing, diagnostic, cancellationToken).ConfigureAwait(false);
            }
            if (inspection.MissingParameters is { Count: > 0 } undeclaredParameters)
            {
                var diagnostic =
                    $"ARM template '{template.ArmJsonBlobName}' does not declare the secure parameter that keeps the existing app " +
                    $"settings: {string.Join(", ", undeclaredParameters)}. It was published before that was added. Nothing was " +
                    "deployed. Publish the current customer template (publish-provisioning-arm-artifacts.yml) and resume.";
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.TemplateParametersMissing, diagnostic, cancellationToken).ConfigureAwait(false);
            }
        }

        // (7.5) HANDLER-05 (Wave 2 pre-dispatch remediation 2026-08-27) — F10:
        //       check globally-namespaced resource names for availability
        //       BEFORE the ~20 min Bicep deploy tries to create them and
        //       fails 90-180s in on a global collision (F10 verbatim: burned
        //       16m35s on the SESSION 2 first deploy because a Service Bus
        //       `-sb` suffix was already reserved globally). Runs AFTER the
        //       inspector (per punchlist: "wire into H2aBicepInfraDeployHandler
        //       after inspector but before runner") and BEFORE the upgrade-
        //       drift branch. Upgrade runs skip it; a fresh run re-entering H2a
        //       after an earlier deploy (resume, retry) finds its own names
        //       taken, which the probe recognises by reading them in the stamp's
        //       resource group (T186 L23 — it used to fail every such re-run).
        if (!TryGetNonEmpty(parameters, ProvisionedOnParameterKey, out _))
        {
            try
            {
                var nameCheckRequest = new ResourceNameAvailabilityRequest(
                    SubscriptionId: subscriptionId,
                    Names: BuildGloballyNamespacedNameChecks(envelope.CustomerId, environmentName, ebillingEnabled),
                    ResourceGroupName: StampResourceGroupName(envelope.CustomerId, environmentName));
                var nameResult = await _nameAvailabilityProbe
                    .CheckAvailabilityAsync(nameCheckRequest, cancellationToken).ConfigureAwait(false);
                if (nameResult is ResourceNameAvailabilityResult.Conflict conflict)
                {
                    var diagnostic =
                        $"Globally-namespaced resource name collision: {conflict.Kind} name '{conflict.ConflictingName}' " +
                        $"is unavailable ({conflict.Reason}). H2a fails fast per HANDLER-05 (F10 remediation) — " +
                        "operator must rename the resource in the Bicep template (or wait for the current owner " +
                        "to release the name) before re-running H2a. Sparing the 20 min deploy window a global-name " +
                        "collision would otherwise burn.";
                    return await FailAsync(run, etag, FailureClass.Resumable,
                        BicepDeployRejectionCodes.ResourceNameTaken, diagnostic, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Infra fault (ARM SDK connection drop, etc.) — do NOT block
                // the deploy on a probe-side outage; log + proceed. The Bicep
                // deploy itself will surface real collisions if any exist.
                _logger.LogWarning(ex,
                    "H2a resource-name availability probe infra fault (proceeding): " +
                    "runId={RunId} customerId={CustomerId}",
                    envelope.RunId, envelope.CustomerId);
            }
        }

        // (8) Upgrade-mode branch: if `provisionedOn` is populated, run
        //     what-if FIRST + REJECT on drift.
        if (TryGetNonEmpty(parameters, ProvisionedOnParameterKey, out var provisionedOnRaw))
        {
            _logger.LogInformation(
                "H2a upgrade mode detected: runId={RunId} customerId={CustomerId} provisionedOn={ProvisionedOn}",
                envelope.RunId, envelope.CustomerId, provisionedOnRaw);
            try
            {
                var driftResult = await _driftDetector.DetectDriftAsync(request, cancellationToken)
                    .ConfigureAwait(false);
                if (driftResult is UpgradeDriftDetectionResult.DriftDetected drift)
                {
                    var driftReportPath = await WriteDriftReportAsync(
                        envelope.CustomerId, drift.DriftReport, cancellationToken).ConfigureAwait(false);
                    var diagnostic =
                        $"Upgrade-mode drift detected for '{envelope.CustomerId}' — default REJECT per §14A.5 Option B. " +
                        $"Drift report: {driftReportPath}. Operator must reconcile drift before re-running H2a " +
                        $"(accept-and-apply would silently overwrite operator-intended state).";
                    return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                        BicepDeployRejectionCodes.UpgradeModeDrift, diagnostic, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var fault = SettingsCallFault.Of(ex); // The what-if sends app-setting values: ARM's text and the exception go nowhere.
                _logger.LogError(
                    "H2a upgrade drift-detector infrastructure fault: runId={RunId} customerId={CustomerId} fault={Fault}",
                    envelope.RunId, envelope.CustomerId, fault);
                var diagnostic =
                    $"Upgrade drift detector infrastructure error (ARM what-if): {fault}. " +
                    "Verify the L2 identity has 'Reader' RBAC on the target subscription (ARM what-if).";
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.UpgradeModeDrift, diagnostic, cancellationToken).ConfigureAwait(false);
            }
        }

        // (8.5) Task 247 (owner 2026-10-06): the OpenAI deployment set is NOT recomposed here. Every
        //       deployment in it is one the BFF calls by name, so dropping one would deploy a stamp that
        //       fails at runtime. A subscription without the quota or model availability the set needs
        //       fails H0 (azure-openai-tpm-headroom / openai-pin-freshness) before anything is deployed.

        // (9) Invoke the deploy runner. This is the long-running (10–20 min)
        //     step per FR-22 / R20 — the reconciler owns keeping the ambient
        //     Service Bus lock alive.
        BicepDeployOutcome outcome;
        try
        {
            outcome = await _runner.DeployAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var fault = SettingsCallFault.Of(ex); // The deployment sends app-setting values: ARM's text and the exception go nowhere.
            _logger.LogError(
                "H2a Bicep-deploy infrastructure fault: runId={RunId} customerId={CustomerId} fault={Fault}",
                envelope.RunId, envelope.CustomerId, fault);
            var diagnostic =
                $"Bicep deploy infrastructure error: {fault}. " +
                "Partial resource state may exist — treated as Quarantine-required per §4C.";
            await CompareAppSettingsAsync(run, request, stampGroup, stampApp, envelope, cancellationToken).ConfigureAwait(false);
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BicepDeployRejectionCodes.BicepDeployFailed, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        if (outcome is BicepDeployOutcome.Failure runnerFailure)
        {
            // HANDLER-06 (Wave 2 pre-dispatch remediation 2026-08-27) — F11:
            // route CogSvc-soft-lock exhaustion to Resumable +
            // CogSvcSoftLockPersistent (operator retries later once the
            // concurrent CogSvc operation completes; NOT Quarantine because
            // no partial state was committed — the whole ARM deploy rolls
            // back on 409 RequestConflict).
            await CompareAppSettingsAsync(run, request, stampGroup, stampApp, envelope, cancellationToken).ConfigureAwait(false);
            if (runnerFailure.Diagnostic.StartsWith(
                    ArmDeploymentRunner.CogSvcSoftLockDiagnosticPrefix, StringComparison.Ordinal))
            {
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.CogSvcSoftLockPersistent, runnerFailure.Diagnostic, cancellationToken)
                    .ConfigureAwait(false);
            }
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BicepDeployRejectionCodes.BicepDeployFailed, runnerFailure.Diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        var outputs = ((BicepDeployOutcome.Success)outcome).Outputs;
        var missingOutputs = MissingOutputs(outputs);
        if (missingOutputs.Count > 0)
        {
            var diagnostic =
                $"Bicep deploy for '{envelope.CustomerId}' completed but returned incomplete outputs — blank: " +
                $"{string.Join(", ", missingOutputs)}. " +
                "Verify infrastructure/bicep outputs surface all fields required by BicepDeployOutputs.";
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BicepDeployRejectionCodes.BicepDeployOutputsIncomplete, diagnostic, cancellationToken).ConfigureAwait(false);
        }

        // (9.5) Read production back: every setting of the first read is there, and the ones whose value the template changed are
        //       recorded by name (the template's own names win).
        var (missingAfter, unreadableAfter) = await CompareAppSettingsAsync(
            run, request, outputs.ResourceGroupName, outputs.AppServiceName, envelope, cancellationToken).ConfigureAwait(false);
        if (unreadableAfter is not null)
        {
            return await FailAsync(run, etag, FailureClass.Resumable, BicepDeployRejectionCodes.AppSettingsUnreadable,
                $"The redeploy of '{outputs.AppServiceName}' finished, but its app settings could not be read back: " +
                $"{unreadableAfter}. Resume: H2a runs again and compares them first.", cancellationToken).ConfigureAwait(false);
        }
        if (missingAfter.Count > 0)
        {
            return await FailAsync(run, etag, FailureClass.QuarantineRequired, BicepDeployRejectionCodes.AppSettingsMissing,
                KeptAppSettings.MissingDiagnostic(outputs.AppServiceName, missingAfter), cancellationToken).ConfigureAwait(false);
        }

        // (10) T1 post-condition — verify keyVaultReferenceIdentity == UAMI on
        //      BOTH slots. This is the entire reason H2a exists as a handler
        //      wrapping the script rather than the script alone (POML
        //      "This handler is the source of truth for T1 clearance.").
        ArmKeyVaultRefProbeResult probeResult;
        try
        {
            var probeInput = new ArmKeyVaultRefProbeInput(
                SubscriptionId: subscriptionId,
                ResourceGroupName: outputs.ResourceGroupName,
                AppServiceName: outputs.AppServiceName,
                StagingSlotName: outputs.AppServiceStagingSlotName,
                ExpectedUserAssignedIdentityResourceId: outputs.UserAssignedIdentityResourceId);
            probeResult = await _armProbe.VerifyKeyVaultReferenceIdentityAsync(probeInput, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H2a T1 probe infrastructure fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            var diagnostic =
                $"T1 probe infrastructure error: {ex.GetType().Name}: {ex.Message}. " +
                "Bicep deploy succeeded but T1 verification could not run — treat as Quarantine-required " +
                "so the operator inspects App Service ARM state before downstream handlers depend on KV refs.";
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BicepDeployRejectionCodes.TrapT1KeyVaultReferenceIdentityMismatch, diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        if (probeResult is ArmKeyVaultRefProbeResult.Mismatch mismatch)
        {
            var diagnostic =
                $"T1 trap NOT cleared for App Service '{outputs.AppServiceName}': expected " +
                $"keyVaultReferenceIdentity == '{outputs.UserAssignedIdentityResourceId}' on both slots; " +
                $"observed prod='{mismatch.ObservedProductionSlotIdentity ?? "(null)"}', " +
                $"staging='{mismatch.ObservedStagingSlotIdentity ?? "(null)"}'. " +
                "Downstream BFF boot will fail resolving @Microsoft.KeyVault(...) refs — Bicep must PATCH " +
                "the identity on both slots before H2a can report success.";
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BicepDeployRejectionCodes.TrapT1KeyVaultReferenceIdentityMismatch, diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        // (10.5) Both slots hold the same pair after the redeploy, so a later swap brings no other state. The template declares
        //        no app settings for the slot; H9 rebuilds the slot's from production before its deploy. One merge: it writes
        //        only a slot that does not hold the pair yet. Only what production held.
        if (directMessage is not null)
        {
            string? slotProblem;
            try
            {
                slotProblem = (await _settingsWriter.MergeAsync(
                    new AppServiceSettingsWriteRequest(subscriptionId, outputs.ResourceGroupName, outputs.AppServiceName,
                        directMessage), cancellationToken).ConfigureAwait(false) as AppServiceSettingsWriteResult.Failure)?.Diagnostic;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                slotProblem = SettingsCallFault.Of(ex);
                _logger.LogError(
                    "H2a Direct message settings slot fault: runId={RunId} customerId={CustomerId} fault={Fault}",
                    envelope.RunId, envelope.CustomerId, slotProblem);
            }
            if (slotProblem is not null)
            {
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BicepDeployRejectionCodes.DirectMessageSettingsSlotFailed,
                    $"The redeploy of '{outputs.AppServiceName}' finished, but its slots could not be confirmed to hold the same " +
                    $"Direct message settings: {slotProblem}. Resume: H2a runs again and writes only what a slot lacks.",
                    cancellationToken).ConfigureAwait(false);
            }
        }

        // (11) All post-conditions cleared — write outputs to interStepState +
        //      advance Cosmos state. Downstream reconciler (wave C5) fans out
        //      to H2b / H4 / H5.
        stopwatch.Stop();
        _logger.LogInformation(
            "H2a Bicep infra-deploy succeeded: runId={RunId} customerId={CustomerId} durationMs={DurationMs} " +
            "tenancyModel={TenancyModel} signalRDeployed={SignalRDeployed}",
            envelope.RunId, envelope.CustomerId, stopwatch.ElapsedMilliseconds,
            request.TenancyModel, outputs.SignalRDeployed);

        return await MarkCompleteAsync(run, etag, idempotencyKey, outputs, envelope, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Every app setting of both slots, or why they could not be read (never a value).</summary>
    private async Task<(AppServiceSettingsReadResult.Read? Read, string? Unreadable)> ReadAppSettingsAsync(
        string subscriptionId, string resourceGroupName, string appServiceName, bool missingAppIsAnswer,
        HandlerEnvelope envelope, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _settingsReader.ReadAsync(
                new AppServiceSettingsReadRequest(subscriptionId, resourceGroupName, appServiceName, Names: null, missingAppIsAnswer),
                cancellationToken).ConfigureAwait(false);
            return result is AppServiceSettingsReadResult.Read read
                ? (read, null)
                : (null, (result as AppServiceSettingsReadResult.Failure)?.Diagnostic ?? "no result");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var fault = SettingsCallFault.Of(ex);
            _logger.LogWarning(
                "H2a could not read the app settings: runId={RunId} customerId={CustomerId} appService={AppService} fault={Fault}",
                envelope.RunId, envelope.CustomerId, appServiceName, fault);
            return (null, fault);
        }
    }

    /// <summary>
    /// Compares production's app settings after a deploy with those it held before it: returns the names of the run's first read
    /// that are gone, and records on the run the names whose value the template changed. Names only.
    /// </summary>
    private async Task<(IReadOnlyList<string> Missing, string? Unreadable)> CompareAppSettingsAsync(
        ProvisioningRun run, BicepDeployRequest request, string resourceGroupName, string appServiceName,
        HandlerEnvelope envelope, CancellationToken cancellationToken)
    {
        if (request.ExistingAppSettings is not { Count: > 0 } before)
        {
            return ([], null);
        }
        var (read, unreadable) = await ReadAppSettingsAsync(
            request.SubscriptionId, resourceGroupName, appServiceName, missingAppIsAnswer: false, envelope, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            return ([], unreadable);
        }
        var after = new Dictionary<string, string>(
            read.Slots.GetValueOrDefault(ArmAppServiceSettingsWriter.ProductionSlotName) ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase); // The template's join and App Service compare names the same way.
        var changed = before.Where(b => after.TryGetValue(b.Key, out var now) && !string.Equals(now, b.Value, StringComparison.Ordinal))
            .Select(b => b.Key)
            .Union(run.InterStepState.AppSettingNamesChangedByTemplate ?? [], StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        run.InterStepState.AppSettingNamesChangedByTemplate = changed;
        _logger.LogInformation(
            "H2a app settings after the redeploy: runId={RunId} customerId={CustomerId} appService={AppService} kept={KeptCount} " +
            "changedByTemplate={ChangedNames}",
            envelope.RunId, envelope.CustomerId, appServiceName, before.Count - changed.Count, string.Join(",", changed));
        return (KeptAppSettings.Missing(run.InterStepState.ProductionAppSettingNames, after.Keys), null);
    }

    /// <summary>
    /// HANDLER-05 (Wave 2 pre-dispatch remediation 2026-08-27): builds the
    /// list of (kind, name) tuples the resource-name availability probe
    /// checks BEFORE the Bicep deploy fires. Names MUST mirror the
    /// customer.bicep naming convention verbatim (any drift = false
    /// positives / negatives):
    ///   - Storage: <c>take(toLower(replace('sprk{customerId}{env}sa', '-', '')), 24)</c>
    ///     (customer.bicep line 141)
    ///   - Service Bus namespace: <c>spaarke-{customerId}-{env}-sbus</c>
    ///     (customer.bicep <c>serviceBusName</c>; the <c>-sbus</c> suffix exists
    ///     because F10 found Azure reserves names ending in <c>-sb</c>. Until task
    ///     245a this check probed <c>sprk-{customerId}-{env}-sb</c> — a name the
    ///     template never creates, so it verified nothing.)
    /// When <paramref name="ebillingEnabled"/> is true (customer.bicep <c>deployEbilling</c>), two
    /// more names, mirroring PRQ-C-03 and customer.bicep exactly:
    ///   - eBilling storage: <c>take(toLower(replace('sprk{customerId}{env}bill', '-', '')), 24)</c>
    ///     (customer.bicep <c>ebillingStorageAccountName</c>)
    ///   - Content Understanding subdomain: <c>sprk-{customerId}-{env}-cu</c>
    ///     (customer.bicep <c>contentUnderstandingName</c>; the account's custom subdomain)
    /// Key Vault is omitted for now (see <see cref="ResourceNameKind.KeyVault"/>
    /// enum comment — Azure.ResourceManager.KeyVault not currently a project
    /// dependency). Exposed <c>internal</c> so unit tests can validate the
    /// naming logic without invoking the handler.
    /// </summary>
    internal static IReadOnlyList<ResourceNameCheckEntry> BuildGloballyNamespacedNameChecks(
        string customerId,
        string environmentName,
        bool ebillingEnabled = false)
    {
        var baseName = $"sprk{customerId}{environmentName}";
        // Storage: lowercase + no hyphens + 24-char cap (customer.bicep line 141).
        var storageName = TruncateTo(
            $"{baseName}sa".ToLowerInvariant().Replace("-", string.Empty, StringComparison.Ordinal),
            24);
        // Service Bus namespace: exactly customer.bicep's serviceBusName
        // ('spaarke-${customerId}-${environmentName}-sbus'); 50-char cap per ARM
        // is well within the customerId (≤8) + env-name budget.
        var sbName = $"spaarke-{customerId}-{environmentName}-sbus";
        var checks = new List<ResourceNameCheckEntry>
        {
            new(ResourceNameKind.StorageAccount, storageName),
            new(ResourceNameKind.ServiceBusNamespace, sbName),
        };
        if (ebillingEnabled)
        {
            checks.Add(new(ResourceNameKind.StorageAccount, TruncateTo(
                $"{baseName}bill".ToLowerInvariant().Replace("-", string.Empty, StringComparison.Ordinal),
                24)));
            checks.Add(new(ResourceNameKind.CognitiveServicesSubdomain,
                Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain.ContentUnderstandingAccount.Name(customerId, environmentName)));
        }
        return checks;
    }

    /// <summary>The stamp's resource group — exactly customer.bicep's <c>resourceGroupName</c> (<c>rg-spaarke-{customerId}-{env}</c>).</summary>
    internal static string StampResourceGroupName(string customerId, string environmentName)
        => $"rg-spaarke-{customerId}-{environmentName}";

    /// <summary>The stamp's BFF App Service — exactly customer.bicep's <c>bffApi</c> name (<c>sprk-{customerId}-{env}-api</c>).</summary>
    internal static string StampAppServiceName(string customerId, string environmentName)
        => $"sprk-{customerId}-{environmentName}-api";

    private static string TruncateTo(string value, int max)
        => value.Length <= max ? value : value.Substring(0, max);

    /// <summary>
    /// Computes the deterministic H2a idempotency key:
    /// <c>infra-{customerId}-{bicepVer}</c>. Exposed internal so unit tests
    /// can construct expected keys without duplicating the format.
    /// </summary>
    internal static string BuildIdempotencyKey(string customerId, string bicepVer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(bicepVer);
        return $"infra-{customerId}-{bicepVer}";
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

    /// <summary>
    /// Names of the required <see cref="BicepDeployOutputs"/> string fields that are blank.
    /// Empty list = complete. Every field here is persisted to InterStepState or used by the
    /// T1 post-condition, so a blank one is a template/runner defect, not a transient fault.
    /// </summary>
    private static IReadOnlyList<string> MissingOutputs(BicepDeployOutputs outputs)
    {
        var missing = new List<string>();
        void Check(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) missing.Add(name);
        }

        Check(outputs.ResourceGroupName, nameof(BicepDeployOutputs.ResourceGroupName));
        Check(outputs.UserAssignedIdentityResourceId, nameof(BicepDeployOutputs.UserAssignedIdentityResourceId));
        Check(outputs.UserAssignedIdentityObjectId, nameof(BicepDeployOutputs.UserAssignedIdentityObjectId));
        Check(outputs.UserAssignedIdentityClientId, nameof(BicepDeployOutputs.UserAssignedIdentityClientId));
        Check(outputs.AppServiceName, nameof(BicepDeployOutputs.AppServiceName));
        Check(outputs.AppServiceStagingSlotName, nameof(BicepDeployOutputs.AppServiceStagingSlotName));
        Check(outputs.OpenAiEndpoint, nameof(BicepDeployOutputs.OpenAiEndpoint));
        Check(outputs.AiSearchEndpoint, nameof(BicepDeployOutputs.AiSearchEndpoint));
        Check(outputs.CosmosEndpoint, nameof(BicepDeployOutputs.CosmosEndpoint));
        Check(outputs.KeyVaultName, nameof(BicepDeployOutputs.KeyVaultName));
        Check(outputs.KeyVaultUri, nameof(BicepDeployOutputs.KeyVaultUri));
        Check(outputs.ServiceBusFullyQualifiedNamespace, nameof(BicepDeployOutputs.ServiceBusFullyQualifiedNamespace));
        Check(outputs.RedisEndpoint, nameof(BicepDeployOutputs.RedisEndpoint));
        Check(outputs.ContentSafetyEndpoint, nameof(BicepDeployOutputs.ContentSafetyEndpoint));
        Check(outputs.StorageBlobEndpoint, nameof(BicepDeployOutputs.StorageBlobEndpoint));
        Check(outputs.OntologyWriterClientId, nameof(BicepDeployOutputs.OntologyWriterClientId));
        Check(outputs.OntologyWriterObjectId, nameof(BicepDeployOutputs.OntologyWriterObjectId));
        // ISS-022: required only when SignalR was deployed — H4b's keyless connection string needs the host.
        if (outputs.SignalRDeployed) Check(outputs.SignalRHostName, nameof(BicepDeployOutputs.SignalRHostName));
        // eBilling: required only when deployed — H4b needs the Content Understanding endpoint, H4b the file store's.
        if (outputs.EbillingDeployed)
        {
            Check(outputs.EbillingFileStoreBlobEndpoint, nameof(BicepDeployOutputs.EbillingFileStoreBlobEndpoint));
            Check(outputs.ContentUnderstandingEndpoint, nameof(BicepDeployOutputs.ContentUnderstandingEndpoint));
            Check(outputs.ContentUnderstandingName, nameof(BicepDeployOutputs.ContentUnderstandingName));
        }
        return missing;
    }

    private async Task<string> WriteDriftReportAsync(
        string customerId,
        string driftReport,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_options.RunNotesDirectory);
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var reportPath = Path.Combine(_options.RunNotesDirectory, $"drift-{customerId}-{timestamp}.md");
        var body =
            $"# H2a upgrade-mode drift report\n\n" +
            $"- **Customer**: `{customerId}`\n" +
            $"- **Timestamp (UTC)**: {DateTimeOffset.UtcNow:O}\n" +
            $"- **Decision**: REJECT (§14A.5 default Option B)\n\n" +
            $"## Raw `az deployment sub what-if` output\n\n```\n{driftReport}\n```\n";
        await File.WriteAllTextAsync(reportPath, body, cancellationToken).ConfigureAwait(false);
        return reportPath;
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

        run.RecordFailureGate($"h2a-{rejectionCode}", HandlerIdentifier);

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H2a failure state write LOST optimistic-concurrency race: " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H2a failure state write raced with row delete: runId={RunId} customerId={CustomerId}",
                run.RunId, run.CustomerId);
        }

        return new HandlerResult.Failure(failureClass, rejectionCode, diagnostic);
    }

    private async Task<HandlerResult> MarkCompleteAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        BicepDeployOutputs outputs,
        HandlerEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var startedAt = completedAt - TimeSpan.FromMilliseconds(1);

        run.MarkPhaseSucceeded(HandlerIdentifier); // Reconciler observes + fans out to H2b/H4/H5.
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.ErrorDetail = null;

        // Populate interStepState (design.md §6.2) — one write per key. Every
        // customer-stamp value a later handler needs is persisted HERE (task
        // 245a, G25): before, RG / App Service / slot / KV / UAMI resource id
        // were mapped from ARM and then dropped, and downstream handlers read
        // them from run parameters nobody wrote.
        run.InterStepState.OpenAiEndpoint = outputs.OpenAiEndpoint;
        run.InterStepState.AiSearchEndpoint = outputs.AiSearchEndpoint;
        run.InterStepState.CosmosEndpoint = outputs.CosmosEndpoint;
        run.InterStepState.MiObjectId = outputs.UserAssignedIdentityObjectId;
        run.InterStepState.MiClientId = outputs.UserAssignedIdentityClientId;
        run.InterStepState.ResourceGroupName = outputs.ResourceGroupName;
        run.InterStepState.AppServiceName = outputs.AppServiceName;
        run.InterStepState.AppServiceStagingSlotName = outputs.AppServiceStagingSlotName;
        run.InterStepState.KeyVaultName = outputs.KeyVaultName;
        run.InterStepState.KeyVaultUri = outputs.KeyVaultUri;
        run.InterStepState.MiResourceId = outputs.UserAssignedIdentityResourceId;
        run.InterStepState.ServiceBusFullyQualifiedNamespace = outputs.ServiceBusFullyQualifiedNamespace;
        run.InterStepState.RedisEndpoint = outputs.RedisEndpoint;
        run.InterStepState.ContentSafetyEndpoint = outputs.ContentSafetyEndpoint;
        run.InterStepState.StorageBlobEndpoint = outputs.StorageBlobEndpoint;
        run.InterStepState.OntologyWriterClientId = outputs.OntologyWriterClientId;
        run.InterStepState.OntologyWriterObjectId = outputs.OntologyWriterObjectId;
        // ISS-022: set only when SignalR was deployed; null otherwise, so H4b writes no SignalR setting.
        run.InterStepState.SignalRHostName = outputs.SignalRDeployed ? outputs.SignalRHostName : null;
        // eBilling (#2232 / #1915): the flag always; the endpoints only when deployed (null otherwise), so H4b writes no
        // eBilling setting and H4b skips the Content Understanding setup on a stamp without eBilling.
        run.InterStepState.EbillingDeployed = outputs.EbillingDeployed;
        run.InterStepState.EbillingFileStoreBlobEndpoint = outputs.EbillingDeployed ? outputs.EbillingFileStoreBlobEndpoint : null;
        run.InterStepState.ContentUnderstandingEndpoint = outputs.EbillingDeployed ? outputs.ContentUnderstandingEndpoint : null;

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H2a success state write LOST optimistic-concurrency race: " +
                "runId={RunId} customerId={CustomerId} winningStatus={WinningStatus}",
                run.RunId, run.CustomerId, conflict.Current.Run.Status);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: BicepDeployRejectionCodes.ConcurrentWriteConflict,
                Diagnostic: $"Concurrent write advanced run '{run.RunId}' between H2a read + write. " +
                             $"Winning status: {conflict.Current.Run.Status}. Resume will re-run H2a.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H2a success state write raced with row delete: runId={RunId} customerId={CustomerId}",
                run.RunId, run.CustomerId);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: BicepDeployRejectionCodes.RunDeletedDuringDeploy,
                Diagnostic: $"ProvisioningRun '{run.RunId}' was deleted while H2a was in flight.");
        }

        return new HandlerResult.Success(idempotencyKey);
    }
}
