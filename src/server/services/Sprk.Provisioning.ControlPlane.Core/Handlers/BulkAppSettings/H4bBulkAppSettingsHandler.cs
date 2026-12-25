// -----------------------------------------------------------------------------
// H4bBulkAppSettingsHandler.cs
//
// Task 201 — H4b BulkAppSettings handler. Applies ALL required BFF app
// settings from the canonical secret-catalog manifest — every secret's
// app_settings as a Key Vault reference plus the per_env_settings values —
// in ONE write per slot → ONE App Service restart cycle, then polls /healthz
// to prove the BFF booted; on failure, fetches container docker logs from
// Kudu SCM + parses for the failing IOptions module name. Kills the F20 /
// F20a progressive fail-fast chain.
//
// Task 253 (G38): H4b used to run `pwsh -File` on the generated
// Configure-AppServiceSettings.generated.ps1. The Worker host (App Service
// DOTNETCORE|10.0) has no pwsh and no scripts/ folder, so H4b now computes the
// same settings in C# (BuildDesiredSettings — parity-tested against the
// generated script) and merges them through IAppServiceSettingsWriter (ARM
// SDK). The generated script stays an operator artifact; nothing in L2 runs it.
//
// FLOW:
//   (1) Load ProvisioningRun.
//   (2) Guards: intake tenantId / subscriptionId; H2a outputs
//       InterStepState.KeyVaultName / ResourceGroupName / AppServiceName
//       (task 245a — these were read from run parameters nobody wrote).
//       environmentName = IntakeParameterCatalog.ResolveEnvironmentName.
//   (3) Read the manifest; its content version is secretsVer (task 245b —
//       formerly a run parameter nothing wrote).
//   (4) Idempotency Level-3: appsettings-{environmentName}-{secretsVer}.
//   (5) Resolve each non-literal entry through PerEnvSourceCatalog (typed
//       InterStepState output or intake value); required-and-missing =
//       Resumable Failure BEFORE any write. An optional (`required: false`)
//       entry without a value is not written, and a value already on the site
//       is left alone (T254). An indexed entry (task 255) is written as
//       {key}__0..{key}__{n-1}, and every other {key}__* setting is removed.
//       The customer workforce tenant list (task 255, INCOMING-141) is
//       re-validated with CustomerWorkforceTenantsRule in step (2) — the rule
//       POST /api/runs applied — before anything is written.
//   (5b) eBilling (InterStepState.EbillingDeployed): set the stamp's Content
//       Understanding model defaults and create its invoice analyzers
//       (IContentUnderstandingAnalyzerDeployer, as the L2 identity) BEFORE any
//       setting is written. This write is what turns Ebilling__Enabled on — and on
//       an upgrade run it restarts the live BFF — so the analyzers must exist
//       first; a failed setup fails H4b with nothing written. (It ran in H12a,
//       after H9 had already made the BFF live with eBilling on.)
//   (6) Merge the settings into the production site and the staging slot
//       (IAppServiceSettingsWriter — merge, never replace; no write when a slot
//       already matches). An ARM refusal = Resumable.
//   (7) Poll /healthz with 8-min backoff. Success = advance state.
//   (8) On healthz timeout, fetch docker logs from Kudu + parse for
//       `Unhandled exception. System.InvalidOperationException:` line +
//       extract IOptions module name. Return QuarantineRequired w/
//       actionable diagnostic.
//   (9) MarkComplete — write CompletedPhase(H4b, idempotencyKey).
//
// ADR-028 discipline: per-env values (endpoints, public GUIDs) pass through
// this handler as LOCAL VARIABLES ONLY — handed to the writer, never
// serialized back into Cosmos.Parameters, InterStepState, or Log* calls (the
// writer logs setting NAMES only).
// -----------------------------------------------------------------------------

using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;

namespace Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

/// <inheritdoc cref="IProvisioningHandler"/>
public sealed class H4bBulkAppSettingsHandler : IProvisioningHandler
{
    /// <summary>Handler identifier — matches HandlerIds.H4b.</summary>
    public const string HandlerIdentifier = HandlerIds.H4b;

    /// <summary>Non-secret parameter key carrying the Entra tenant id (§4D I1).</summary>
    public const string TenantIdParameterKey = "tenantId";

    /// <summary>Set on a stamp that has been provisioned before (upgrade run) — as in H0, H2a and H4 (T186 L28).</summary>
    public const string ProvisionedOnParameterKey = "provisionedOn";

    /// <summary>Non-secret parameter key carrying the target subscription id.</summary>
    public const string SubscriptionIdParameterKey = "subscriptionId";

    /// <summary>
    /// Parses the first fail-fast IOptions module name from a container docker
    /// log. Matches the SESSION 2 verbatim pattern
    /// <c>Unhandled exception. System.InvalidOperationException: {SectionKey}:{FieldKey}
    /// (or {FallbackKey}) configuration is required for {Module}.</c> and
    /// the shorter <c>configuration is required for {Module}.</c> variant.
    /// </summary>
    private static readonly Regex FailFastPattern = new(
        @"Unhandled exception\. System\.InvalidOperationException:\s*(?<detail>[^\r\n]+)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        matchTimeout: TimeSpan.FromSeconds(1));

    /// <summary>
    /// Secondary regex — pulls the "for {Module}" phrase from the detail line
    /// when the fail-fast text follows the SESSION 2 pattern (SpeAdminModule /
    /// AiPersistenceModule / ...). Best-effort; some IOptions validators emit
    /// different shapes.
    /// </summary>
    private static readonly Regex ModuleNamePattern = new(
        @"(?:required\s+for|for)\s+(?<module>[A-Za-z][A-Za-z0-9_]*Module)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        matchTimeout: TimeSpan.FromSeconds(1));

    private readonly IProvisioningRunRepository _repository;
    private readonly IPerEnvSettingsManifest _manifest;
    private readonly IAppServiceSettingsWriter _settingsWriter;
    private readonly IHealthzProbe _healthzProbe;
    private readonly IContainerLogFetcher _logFetcher;
    private readonly IContentUnderstandingAnalyzerDeployer _contentUnderstanding;
    private readonly BulkAppSettingsOptions _options;
    private readonly IOptions<ReservedTenantsOptions> _reservedTenants;
    private readonly ILogger<H4bBulkAppSettingsHandler> _logger;

    /// <inheritdoc/>
    public string HandlerId => HandlerIdentifier;

    /// <summary>Constructs the H4b handler.</summary>
    public H4bBulkAppSettingsHandler(
        IProvisioningRunRepository repository,
        IPerEnvSettingsManifest manifest,
        IAppServiceSettingsWriter settingsWriter,
        IHealthzProbe healthzProbe,
        IContainerLogFetcher logFetcher,
        IContentUnderstandingAnalyzerDeployer contentUnderstanding,
        IOptions<BulkAppSettingsOptions> options,
        IOptions<ReservedTenantsOptions> reservedTenants,
        ILogger<H4bBulkAppSettingsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(settingsWriter);
        ArgumentNullException.ThrowIfNull(healthzProbe);
        ArgumentNullException.ThrowIfNull(logFetcher);
        ArgumentNullException.ThrowIfNull(contentUnderstanding);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(reservedTenants);
        ArgumentNullException.ThrowIfNull(logger);

        _repository = repository;
        _manifest = manifest;
        _settingsWriter = settingsWriter;
        _healthzProbe = healthzProbe;
        _logFetcher = logFetcher;
        _contentUnderstanding = contentUnderstanding;
        _options = options.Value;
        _reservedTenants = reservedTenants;   // read per run: validated at Worker start (ValidateOnStart)
        _logger = logger;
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
                $"H4bBulkAppSettingsHandler invoked with mismatched HandlerId '{envelope.HandlerId}' " +
                $"(expected '{HandlerIdentifier}').");
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation(
            "H4b BulkAppSettings starting: runId={RunId} customerId={CustomerId}",
            envelope.RunId, envelope.CustomerId);

        // (1) Load ProvisioningRun.
        var read = await _repository.ReadRunAsync(envelope.CustomerId, envelope.RunId, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            _logger.LogWarning(
                "H4b aborted — ProvisioningRun not found: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: BulkAppSettingsRejectionCodes.RunNotFound,
                Diagnostic: $"ProvisioningRun '{envelope.RunId}' not found in customer partition '{envelope.CustomerId}'.");
        }

        var run = read.Run;
        var etag = read.ETag;
        var parameters = run.Parameters.NonSecret;

        // (2) Parameter guards.
        if (!TryGetNonEmpty(parameters, TenantIdParameterKey, out var tenantId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.MissingTenantId,
                "Run parameter 'tenantId' is required by H4b (§4D I1 no-hardcoded-tenant).",
                cancellationToken).ConfigureAwait(false);
        }
        if (!TryGetNonEmpty(parameters, SubscriptionIdParameterKey, out var subscriptionId))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.MissingSubscriptionId,
                "Run parameter 'subscriptionId' is required by H4b.",
                cancellationToken).ConfigureAwait(false);
        }
        // T255 (INCOMING-141): the customer workforce tenant list, checked with the rule POST /api/runs applied
        // (defence in depth — a run document written before T255, or edited, must not put a CIAM tenant (the BFF
        // would not start) or Spaarke's own tenant (it would admit Spaarke's staff) on a slot).
        parameters.TryGetValue(IntakeParameterCatalog.CustomerWorkforceTenantIds, out var workforceTenantsValue);
        if (CustomerWorkforceTenantsRule.Validate(run.TenancyModel, tenantId, workforceTenantsValue, _reservedTenants.Value.Parsed())
            is CustomerWorkforceTenantsOutcome.Invalid workforceTenants)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                workforceTenants.RejectionCode,
                $"H4b will not write {CustomerWorkforceTenantsRule.AppSettingBaseName}__N: {workforceTenants.Diagnostic} " +
                "Intake is fixed per run — start a new run with a valid value.",
                cancellationToken).ConfigureAwait(false);
        }

        // Customer-stamp identifiers are H2a outputs (task 245a): H2a persists them from the
        // ARM deployment; nothing ever wrote them as run parameters.
        var keyVaultName = run.InterStepState.KeyVaultName;
        if (string.IsNullOrWhiteSpace(keyVaultName))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.MissingKeyVaultName,
                "InterStepState.KeyVaultName (H2a output) is required by H4b (the vault its Key Vault references name). H2a must complete first.",
                cancellationToken).ConfigureAwait(false);
        }
        var resourceGroupName = run.InterStepState.ResourceGroupName;
        if (string.IsNullOrWhiteSpace(resourceGroupName))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.MissingResourceGroupName,
                "InterStepState.ResourceGroupName (H2a output) is required by H4b (the BFF App Service's resource group). H2a must complete first.",
                cancellationToken).ConfigureAwait(false);
        }
        var appServiceName = run.InterStepState.AppServiceName;
        if (string.IsNullOrWhiteSpace(appServiceName))
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.MissingAppServiceName,
                "InterStepState.AppServiceName (H2a output) is required by H4b (the App Service it writes + /healthz + Kudu URLs). H2a must complete first.",
                cancellationToken).ConfigureAwait(false);
        }
        // One stamp environment for every handler (CreateRun stores it; a pre-245a run resolves
        // to the same default H2a/H2b use).
        var environmentName = IntakeParameterCatalog.ResolveEnvironmentName(parameters);
        // (3) Read the manifest. Its content version is this handler's secretsVer (task 245b) — the
        //     same manifest H4 reads, so the same value.
        PerEnvSettingsManifestReadResult manifestResult;
        try
        {
            manifestResult = await _manifest.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "H4b manifest read infrastructure fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.ManifestReadFailed,
                $"per_env_settings manifest read failed: {ex.GetType().Name}: {ex.Message}.",
                cancellationToken).ConfigureAwait(false);
        }
        if (manifestResult is PerEnvSettingsManifestReadResult.Failure manifestFailure)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.ManifestReadFailed,
                $"Manifest reader reported failure: {manifestFailure.Diagnostic}",
                cancellationToken).ConfigureAwait(false);
        }
        var manifest = (PerEnvSettingsManifestReadResult.Success)manifestResult;

        var idempotencyKey = BuildIdempotencyKey(environmentName, manifest.ContentVersion);

        // (4) Level-3 idempotency: durable no-op on duplicate.
        if (run.CompletedPhases.Any(cp =>
                string.Equals(cp.Phase, HandlerIdentifier, StringComparison.Ordinal)
                && string.Equals(cp.IdempotencyKey, idempotencyKey, StringComparison.Ordinal)))
        {
            _logger.LogInformation(
                "H4b idempotent no-op: runId={RunId} idempotencyKey={IdempotencyKey}",
                envelope.RunId, idempotencyKey);
            return new HandlerResult.Success(idempotencyKey);
        }

        var entries = manifest.Entries;

        // (5) Resolve per-env values through PerEnvSourceCatalog (task 245a): each
        //     source names the typed InterStepState output or intake value it
        //     reads. Required-and-missing fails early BEFORE any write.
        //     Deduplicate by source key (several manifest entries may share one
        //     source, e.g. Graph__ManagedIdentity__ClientId + ManagedIdentity__ClientId
        //     both use uami_client_id).
        var resolvedPerEnv = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolvedLists = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.PerEnvSource == PerEnvSettingSource.Literal)
            {
                // Literals carry their value in the manifest — nothing to resolve.
                continue;
            }

            var sourceKey = entry.ParameterKey!;
            if (!PerEnvSourceCatalog.BySourceKey.TryGetValue(sourceKey, out var source))
            {
                // FilePerEnvSettingsManifest rejects unknown sources at load; this guards a
                // hand-built manifest (tests) or a future reader that skips the check.
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BulkAppSettingsRejectionCodes.ManifestReadFailed,
                    $"per_env_settings entry '{entry.Key}' uses source '{sourceKey}', which is not in PerEnvSourceCatalog.",
                    cancellationToken).ConfigureAwait(false);
            }

            if (entry.Indexed != source.IsList)
            {
                // FilePerEnvSettingsManifest refuses this at load; this guards a hand-built manifest.
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BulkAppSettingsRejectionCodes.ManifestReadFailed,
                    $"per_env_settings entry '{entry.Key}' is {(entry.Indexed ? "indexed" : "not indexed")} but source " +
                    $"'{sourceKey}' is {(source.IsList ? "a list" : "a single value")}.",
                    cancellationToken).ConfigureAwait(false);
            }

            // Dedup AFTER the per-entry checks above: every entry is checked, each source resolved once.
            if (resolvedPerEnv.ContainsKey(sourceKey) || resolvedLists.ContainsKey(sourceKey)) continue;

            if (source.IsList)
            {
                // Task 255: an indexed entry is always required (the manifest reader refuses `required: false`).
                var list = source.ResolveList!(run);
                if (list is null || list.Count == 0 || list.Any(string.IsNullOrWhiteSpace))
                {
                    return await FailAsync(run, etag, FailureClass.Resumable,
                        BulkAppSettingsRejectionCodes.PerEnvInputMissing,
                        $"per_env_settings entry '{entry.Key}' (BFF module '{entry.IOptionsModuleName}') requires the " +
                        $"list '{sourceKey}' from {source.Location}, which is absent or empty — supply it at intake.",
                        cancellationToken).ConfigureAwait(false);
                }
                resolvedLists[sourceKey] = list;
                continue;
            }

            var value = source.Resolve(run);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (!entry.Required)
                {
                    _logger.LogWarning(
                        "H4b skipping optional per_env entry: key={Key} source={SourceKey} required=false",
                        entry.Key, sourceKey);
                    continue;
                }
                var diagnostic =
                    $"per_env_settings entry '{entry.Key}' (BFF module '{entry.IOptionsModuleName}') requires " +
                    $"'{sourceKey}' from {source.Location}, which is absent or empty" +
                    (source.ProducerHandlerId is null
                        ? $" — supply it at intake ({source.Location})."
                        : $" — {source.ProducerHandlerId} must complete before H4b. If {source.ProducerHandlerId} already " +
                          "completed, the run predates this output and a resume does not re-run a completed handler: start a new run.");
                return await FailAsync(run, etag, FailureClass.Resumable,
                    BulkAppSettingsRejectionCodes.PerEnvInputMissing, diagnostic, cancellationToken)
                    .ConfigureAwait(false);
            }
            resolvedPerEnv[sourceKey] = value;
        }

        // (5b) eBilling: the stamp's Content Understanding defaults + invoice analyzers, BEFORE any setting is written.
        //      This write turns Ebilling__Enabled on (and, on an upgrade run, restarts the live BFF with it), so the
        //      analyzers the BFF calls must exist first; a failed setup fails H4b with nothing written to the site.
        if (run.InterStepState.EbillingDeployed == true)
        {
            var cuFailure = await SetUpContentUnderstandingAsync(run, etag, envelope, environmentName, cancellationToken).ConfigureAwait(false);
            if (cuFailure is not null)
            {
                return cuFailure;
            }
        }

        // (6) Build the full settings set — exactly what the generated Configure script wrote — and merge it
        //     into the production site and the staging slot (task 253: ARM SDK, no process).
        var settings = BuildDesiredSettings(manifest, keyVaultName, resolvedPerEnv, resolvedLists);
        var exclusiveListKeys = ExclusiveListKeys(manifest, resolvedLists);

        AppServiceSettingsWriteResult writeResult;
        try
        {
            writeResult = await _settingsWriter.MergeAsync(
                new AppServiceSettingsWriteRequest(subscriptionId, resourceGroupName, appServiceName, settings, exclusiveListKeys),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Transport faults, an ARM call timing out (OperationCanceledException without caller cancellation) and
            // credential failures land here: nothing is known to be written in full — Resumable, a re-run converges.
            var fault = SettingsCallFault.Of(ex);
            _logger.LogError(
                "H4b app-settings write infrastructure fault: runId={RunId} customerId={CustomerId} fault={Fault}",
                envelope.RunId, envelope.CustomerId, fault);
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.AppSettingsWriteFailed,
                $"App-settings write to App Service '{appServiceName}' failed: {fault}",
                cancellationToken).ConfigureAwait(false);
        }

        if (writeResult is AppServiceSettingsWriteResult.Failure writeFailure)
        {
            return await FailAsync(run, etag, FailureClass.Resumable,
                BulkAppSettingsRejectionCodes.AppSettingsWriteFailed, writeFailure.Diagnostic, cancellationToken)
                .ConfigureAwait(false);
        }

        run.InterStepState.RewrittenAppSettingLists = [.. exclusiveListKeys];

        _logger.LogInformation(
            "H4b app settings in place: runId={RunId} customerId={CustomerId} settings={SettingCount} " +
            "keyVaultReferences={ReferenceCount} perEnvSourcesResolved={SourceCount} slotsWritten={SlotsWritten}",
            envelope.RunId, envelope.CustomerId, settings.Count, manifest.KeyVaultReferences.Count, resolvedPerEnv.Count,
            string.Join(",", ((AppServiceSettingsWriteResult.Success)writeResult).SlotsWritten));

        // (6.5) T186 L28: on a FRESH stamp there is no BFF code to answer /healthz yet — H9 deploys it later (H9
        //       depends on H4b) and verifies the staging slot's health itself before the swap. The site serves only the
        //       platform's default page (/healthz → 404), so polling here could only ever time out and quarantine.
        //       Only a stamp that has been provisioned before (provisionedOn, as in H0/H2a/H4) is running a BFF this
        //       restart can break.
        if (!TryGetNonEmpty(parameters, ProvisionedOnParameterKey, out _))
        {
            stopwatch.Stop();
            _logger.LogInformation(
                "H4b BulkAppSettings succeeded: runId={RunId} customerId={CustomerId} totalMs={TotalMs} — /healthz not polled: " +
                "fresh stamp, no BFF code until H9 (which verifies boot with these settings)",
                envelope.RunId, envelope.CustomerId, stopwatch.ElapsedMilliseconds);
            return await MarkCompleteAsync(run, etag, idempotencyKey, envelope, cancellationToken).ConfigureAwait(false);
        }

        // (7) Poll /healthz.
        //
        // FIC-PROPAGATION-FLAP TOLERANCE (task 205c / punch row A39, §5 item 4
        // verifier addition): this backoff-poll (5 probes / ~8-min budget, see
        // HttpHealthzProbe.DefaultBackoffSchedule) is the CHOSEN mechanism for
        // tolerating Entra's measured ~130s AADSTS70025 federated-credential
        // propagation flap after the auth-v4 §10.2 entries (Graph__Credentials__
        // Order__0 / RequireSecretFreeIdentity, applied via per_env_settings
        // above) are written. Full rationale + the rejected alternative (a
        // pre-apply verified-exchange gate, infeasible because H13's post-
        // App-Service verification runs AFTER H4b in the DAG) is documented in
        // scripts/canonical-secret-catalog/manifest.yaml directly above the
        // Graph__Credentials__Order__0 entry — read that comment before
        // changing this probe's budget or the credential-selection entries.
        var healthzUrl = new Uri(_options.HealthzUrlTemplate.Replace("{appServiceName}", appServiceName, StringComparison.Ordinal));
        var healthResult = await _healthzProbe.ProbeWithBackoffAsync(healthzUrl, cancellationToken).ConfigureAwait(false);

        if (healthResult is HealthzResult.Timeout timeout)
        {
            // (8) Fetch docker logs + parse failing IOptions module.
            string? failingModule = null;
            string? failingDetail = null;
            try
            {
                var logs = await _logFetcher.FetchDockerLogsAsync(appServiceName, cancellationToken).ConfigureAwait(false);
                if (TryParseFailFastModule(logs, out var mod, out var detail))
                {
                    failingModule = mod;
                    failingDetail = detail;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "H4b docker-log fetch failed; falling back to generic timeout diagnostic.");
            }

            var kuduHint =
                _options.KuduHostTemplate.Replace("{appServiceName}", appServiceName, StringComparison.Ordinal) +
                "/api/logs/docker";
            var diag = failingModule is not null
                ? $"BFF fail-fast on {failingModule}: {failingDetail}. /healthz never returned 200 within " +
                  $"backoff budget ({timeout.LastErrorSummary}). Add the missing config to " +
                  "scripts/canonical-secret-catalog/manifest.yaml per_env_settings + regenerate."
                : $"/healthz never returned 200 within backoff budget ({timeout.LastErrorSummary}). " +
                  $"Container docker logs did not carry a parseable fail-fast IOptions exception; " +
                  $"inspect manually at https://{kuduHint}.";
            return await FailAsync(run, etag, FailureClass.QuarantineRequired,
                BulkAppSettingsRejectionCodes.HealthzTimeout, diag, cancellationToken)
                .ConfigureAwait(false);
        }

        var healthSuccess = (HealthzResult.Success)healthResult;
        stopwatch.Stop();
        _logger.LogInformation(
            "H4b BulkAppSettings succeeded: runId={RunId} customerId={CustomerId} healthzMs={HealthzMs} totalMs={TotalMs}",
            envelope.RunId, envelope.CustomerId, (long)healthSuccess.Elapsed.TotalMilliseconds, stopwatch.ElapsedMilliseconds);

        // (9) MarkComplete.
        return await MarkCompleteAsync(run, etag, idempotencyKey, envelope, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deterministic idempotency-key format: <c>appsettings-{env}-{secretsVer}</c>.
    /// Env-scoped (not customer-scoped) because per_env_settings drives an
    /// env-scoped App Service. Exposed internal for test reproducibility.
    /// </summary>
    internal static string BuildIdempotencyKey(string environmentName, string secretsVer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentName);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretsVer);
        return $"appsettings-{environmentName}-{secretsVer}";
    }

    /// <summary>
    /// Task 253 — the settings H4b writes, built exactly as the generated
    /// <c>Configure-AppServiceSettings.generated.ps1</c> builds its <c>$settings</c> array:
    /// <list type="number">
    /// <item>every <c>secrets[].app_settings</c> key as <c>@Microsoft.KeyVault(VaultName={vault};SecretName={secret})</c>;</item>
    /// <item>then every <c>per_env_settings</c> entry — a literal's <c>literal_value</c>, or its source's resolved run
    ///   value. A per-env entry overrides a Key Vault reference with the same key (the script emitted per-env lines
    ///   last and <c>az</c> keeps the last value), e.g. <c>AzureAd__TenantId</c>;</item>
    /// <item>an optional (<c>required: false</c>) entry whose source has no value is left out — and so is never
    ///   written over a value already on the site (T254);</item>
    /// <item>an indexed entry (task 255) becomes <c>{key}__0</c> … <c>{key}__{n-1}</c> from its list source, in list
    ///   order — the generated script's <c>for</c> loop.</item>
    /// </list>
    /// <paramref name="resolvedBySource"/> holds the resolved value per source key; a non-literal entry whose source
    /// is absent from it is an optional one H4b skipped. <paramref name="resolvedListsBySource"/> holds each list
    /// source's values. Internal so the parity test can compare it with the script.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> BuildDesiredSettings(
        PerEnvSettingsManifestReadResult.Success manifest,
        string keyVaultName,
        IReadOnlyDictionary<string, string> resolvedBySource,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedListsBySource = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyVaultName);
        ArgumentNullException.ThrowIfNull(resolvedBySource);

        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var reference in manifest.KeyVaultReferences)
        {
            settings[reference.AppSettingKey] = FormatKeyVaultReference(keyVaultName, reference.SecretName);
        }

        foreach (var entry in manifest.Entries)
        {
            if (entry.PerEnvSource == PerEnvSettingSource.Literal)
            {
                settings[entry.Key] = entry.LiteralValue ?? string.Empty;
            }
            else if (entry.Indexed)
            {
                if (entry.ParameterKey is not null && resolvedListsBySource is not null
                    && resolvedListsBySource.TryGetValue(entry.ParameterKey, out var values))
                {
                    for (var i = 0; i < values.Count; i++)
                    {
                        settings[$"{entry.Key}__{i}"] = values[i];
                    }
                }
            }
            else if (entry.ParameterKey is not null && resolvedBySource.TryGetValue(entry.ParameterKey, out var value))
            {
                settings[entry.Key] = value;
            }
        }

        return settings;
    }

    /// <summary>
    /// Lists the manifest writes entry by entry and the run owns whole: the credential order has exactly the manifest's entries.
    /// An upgrade keeps the existing app settings, so an earlier entry would otherwise stay. Every other list written this way
    /// (<c>Cors__AllowedOrigins</c>) may hold entries a person added, which stay.
    /// </summary>
    internal static readonly IReadOnlyList<string> WholeListsWrittenByEntry = ["Graph__Credentials__Order"];

    /// <summary>
    /// Task 255: the lists H4b writes in full this run, the indexed entries and <see cref="WholeListsWrittenByEntry"/> — the writer
    /// removes every other setting under them on both slots (<see cref="AppServiceSettingsWriteRequest.ExclusiveListKeys"/>).
    /// Internal for the parity test.
    /// </summary>
    internal static IReadOnlyList<string> ExclusiveListKeys(
        PerEnvSettingsManifestReadResult.Success manifest,
        IReadOnlyDictionary<string, IReadOnlyList<string>> resolvedListsBySource)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(resolvedListsBySource);
        return manifest.Entries
            .Where(e => e.Indexed && e.ParameterKey is not null && resolvedListsBySource.ContainsKey(e.ParameterKey))
            .Select(e => e.Key)
            .Concat(WholeListsWrittenByEntry.Where(list => manifest.Entries.Any(e => ArmAppServiceSettingsWriter.IsUnderListKey(e.Key, list))))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The Key Vault reference form the generated script's <c>Format-KvRef</c> emits — the canonical single form
    /// (App Service resolves it with the slot's <c>keyVaultReferenceIdentity</c>, H4 / trap T1).
    /// </summary>
    internal static string FormatKeyVaultReference(string keyVaultName, string secretName)
        => $"@Microsoft.KeyVault(VaultName={keyVaultName};SecretName={secretName})";

    /// <summary>
    /// Parses a container docker log for the first fail-fast IOptions module
    /// name. Returns true + module name + full detail line when the
    /// SESSION 2 pattern
    /// (<c>Unhandled exception. System.InvalidOperationException: ... for XyzModule.</c>)
    /// is found. Exposed internal so H4b test theory can pin log samples.
    /// </summary>
    internal static bool TryParseFailFastModule(string? logs, out string? moduleName, out string? detail)
    {
        moduleName = null;
        detail = null;
        if (string.IsNullOrWhiteSpace(logs)) return false;

        Match ffMatch;
        try { ffMatch = FailFastPattern.Match(logs); }
        catch (RegexMatchTimeoutException) { return false; }
        if (!ffMatch.Success) return false;

        detail = ffMatch.Groups["detail"].Value.Trim();

        Match modMatch;
        try { modMatch = ModuleNamePattern.Match(detail); }
        catch (RegexMatchTimeoutException) { return true; }  // Still return the detail line even if module extraction fails.
        if (modMatch.Success)
        {
            moduleName = modMatch.Groups["module"].Value;
        }
        return true;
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
        run.RecordFailureGate($"h4b-{rejectionCode}", HandlerIdentifier);

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H4b failure state write LOST optimistic-concurrency race: runId={RunId} winningStatus={WinningStatus}",
                run.RunId, conflict.Current.Run.Status);
        }
        else if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H4b failure state write raced with row delete: runId={RunId}", run.RunId);
        }

        return new HandlerResult.Failure(failureClass, rejectionCode, diagnostic);
    }

    /// <summary>
    /// Step (5b): sets the Content Understanding defaults and creates the analyzers (create-if-missing). Returns null on
    /// success, else the failure H4b returns — before it writes any setting.
    /// </summary>
    private async Task<HandlerResult?> SetUpContentUnderstandingAsync(
        ProvisioningRun run,
        string etag,
        HandlerEnvelope envelope,
        string environmentName,
        CancellationToken cancellationToken)
    {
        var cuEndpoint = run.InterStepState.ContentUnderstandingEndpoint;
        if (string.IsNullOrWhiteSpace(cuEndpoint))
        {
            return await FailAsync(run, etag, FailureClass.Resumable, BulkAppSettingsRejectionCodes.ContentUnderstandingEndpointMissing,
                "H2a recorded eBilling as deployed but no Content Understanding endpoint " +
                "(interStepState.contentUnderstandingEndpoint). A resume does not re-run a completed H2a: start a new run. " +
                "No setting was written.", cancellationToken).ConfigureAwait(false);
        }

        ContentUnderstandingSetupOutcome outcome;
        try
        {
            outcome = await _contentUnderstanding.SetUpAsync(
                cuEndpoint, ContentUnderstandingAccount.Name(envelope.CustomerId, environmentName), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // An HttpClient timeout surfaces as TaskCanceledException without caller cancellation: still a Resumable fault.
            _logger.LogError(ex,
                "H4b Content Understanding setup fault: runId={RunId} customerId={CustomerId}",
                envelope.RunId, envelope.CustomerId);
            outcome = new ContentUnderstandingSetupOutcome.Failed($"Content Understanding setup error: {ex.GetType().Name}: {ex.Message}");
        }

        switch (outcome)
        {
            case ContentUnderstandingSetupOutcome.Success success:
                _logger.LogInformation(
                    "H4b Content Understanding ready before the eBilling settings: runId={RunId} customerId={CustomerId} {Summary}",
                    envelope.RunId, envelope.CustomerId, success.Summary);
                return null;
            case ContentUnderstandingSetupOutcome.Differs differs:
                return await FailAsync(run, etag, FailureClass.Resumable, BulkAppSettingsRejectionCodes.ContentUnderstandingAnalyzerDiffers,
                    $"{differs.Diagnostic} No setting was written.", cancellationToken).ConfigureAwait(false);
            case ContentUnderstandingSetupOutcome.Refused refused:
                return await FailAsync(run, etag, FailureClass.Resumable, BulkAppSettingsRejectionCodes.ContentUnderstandingEndpointRefused,
                    $"{refused.Diagnostic} The endpoint is H2a's recorded output and a resume refuses it the same way: cancel this " +
                    "run and start a new one. No setting was written.", cancellationToken).ConfigureAwait(false);
            default:
                var failed = (ContentUnderstandingSetupOutcome.Failed)outcome;
                return await FailAsync(run, etag, FailureClass.Resumable, BulkAppSettingsRejectionCodes.ContentUnderstandingSetupFailed,
                    $"{failed.Diagnostic} No setting was written; resume to continue.", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HandlerResult> MarkCompleteAsync(
        ProvisioningRun run,
        string etag,
        string idempotencyKey,
        HandlerEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var startedAt = completedAt - TimeSpan.FromMilliseconds(1);

        run.MarkPhaseSucceeded(HandlerIdentifier);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIdentifier,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            IdempotencyKey = idempotencyKey,
            JobId = envelope.RunId,
        });
        run.ErrorDetail = null;

        var replace = await _repository.ReplaceRunAsync(run, etag, cancellationToken).ConfigureAwait(false);
        if (replace is ReplaceRunResult.Conflict conflict)
        {
            _logger.LogWarning(
                "H4b success state write LOST optimistic-concurrency race: runId={RunId} winningStatus={WinningStatus}",
                run.RunId, conflict.Current.Run.Status);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: BulkAppSettingsRejectionCodes.ConcurrentWriteConflict,
                Diagnostic: $"Concurrent write advanced run '{run.RunId}' between H4b read + write. " +
                             $"Winning status: {conflict.Current.Run.Status}. Resume will re-run H4b.");
        }
        if (replace is ReplaceRunResult.NotFound)
        {
            _logger.LogWarning(
                "H4b success state write raced with row delete: runId={RunId}", run.RunId);
            return new HandlerResult.Failure(
                Class: FailureClass.Resumable,
                RejectionCode: BulkAppSettingsRejectionCodes.RunDeletedDuringPopulation,
                Diagnostic: $"ProvisioningRun '{run.RunId}' was deleted while H4b was in flight.");
        }

        return new HandlerResult.Success(idempotencyKey);
    }
}
