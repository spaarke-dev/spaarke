// -----------------------------------------------------------------------------
// PerEnvSourceCatalog.cs
//
// Task 245a (G25 — run-context contract). The CLOSED set of non-literal
// `per_env_source` values a manifest `per_env_settings` entry may use, and how
// H4b resolves each one from the run.
//
// Before this catalog, H4b looked every source key up in run.Parameters.NonSecret
// (`kv_vault_uri`, `cosmos_endpoint`, `tenant_id`, …) — keys nothing ever wrote,
// so every real run failed H4b with per-env-input-missing. Each source now names
// exactly where its value lives: a typed InterStepState property written by a
// named handler, an intake parameter (IntakeParameterCatalog), or — for
// `from-intake-parameter:customer_id` (task 238) — the run's own customerId,
// which is intake too (the POST /api/runs body field) but lives on
// run.CustomerId rather than in the nonSecretParameters map.
//
// An unknown source, or a known source key with the wrong origin prefix, fails
// the manifest read (FilePerEnvSettingsManifest) — the same closed-vocabulary
// discipline T226 applied to the secret manifest's value_source.
//
// The source KEY (the part after the colon) also names the generated
// Configure-AppServiceSettings script parameter (PascalCase — the operator
// artifact H4b's settings are parity-tested against, task 253), so it must
// stay stable once used in the manifest.
//
// LIST SOURCES (task 255): a source whose value is a list (ResolveList set) feeds
// only an `indexed: true` manifest entry — H4b writes {key}__0..{key}__{n-1} and
// removes every other {key}__* setting, so a value dropped from the list cannot
// linger on a slot. A scalar source never feeds an indexed entry, nor a list
// source a scalar one (FilePerEnvSettingsManifest refuses both).
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Handlers.BicepInfraDeploy;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

/// <summary>One accepted non-literal <c>per_env_source</c>.</summary>
/// <param name="Expression">The full manifest string, e.g. <c>from-h2a-output:kv_vault_uri</c>.</param>
/// <param name="SourceKey">The part after the colon — also the generated script parameter's base name.</param>
/// <param name="ProducerHandlerId">The handler whose output this is, or <c>null</c> for an intake value.</param>
/// <param name="Location">Where the value lives, for diagnostics (e.g. <c>InterStepState.KeyVaultUri</c>).</param>
/// <param name="Resolve">Reads the value from the run; null/blank when not (yet) present. For a list source it returns
/// null — read <paramref name="ResolveList"/> instead.</param>
/// <param name="ResolveList">Task 255: set only for a LIST source (feeds an <c>indexed: true</c> entry) — the values in
/// order, or null/empty when not present.</param>
public sealed record PerEnvSource(
    string Expression,
    string SourceKey,
    string? ProducerHandlerId,
    string Location,
    Func<ProvisioningRun, string?> Resolve,
    Func<ProvisioningRun, IReadOnlyList<string>?>? ResolveList = null)
{
    /// <summary>True for a list source (task 255).</summary>
    public bool IsList => ResolveList is not null;
}

/// <summary>
/// The closed set of non-literal <c>per_env_source</c> values H4b can resolve.
/// </summary>
public static class PerEnvSourceCatalog
{
    private static readonly PerEnvSource[] Entries =
    [
        Output("from-h2a-output:kv_vault_uri", HandlerIds.H2a, nameof(InterStepState.KeyVaultUri), r => r.InterStepState.KeyVaultUri),
        Output("from-h2a-output:cosmos_endpoint", HandlerIds.H2a, nameof(InterStepState.CosmosEndpoint), r => r.InterStepState.CosmosEndpoint),
        Output("from-h2a-output:uami_client_id", HandlerIds.H2a, nameof(InterStepState.MiClientId), r => r.InterStepState.MiClientId),
        Output("from-h2a-output:service_bus_fqns", HandlerIds.H2a, nameof(InterStepState.ServiceBusFullyQualifiedNamespace), r => r.InterStepState.ServiceBusFullyQualifiedNamespace),
        // T242: the stamp's Azure Managed Redis endpoint (host:10000) — a plain setting; the cache has no keys.
        Output("from-h2a-output:redis_endpoint", HandlerIds.H2a, nameof(InterStepState.RedisEndpoint), r => r.InterStepState.RedisEndpoint),
        // T246: the stamp's Azure AI Content Safety endpoint — a plain setting; the account has local auth disabled.
        Output("from-h2a-output:content_safety_endpoint", HandlerIds.H2a, nameof(InterStepState.ContentSafetyEndpoint), r => r.InterStepState.ContentSafetyEndpoint),
        // T186 follow-up: SessionFileStore:BlobEndpoint — the stamp's chat session-file store; container defaults to ai-chunks.
        Output("from-h2a-output:storage_blob_endpoint", HandlerIds.H2a, nameof(InterStepState.StorageBlobEndpoint), r => r.InterStepState.StorageBlobEndpoint),
        // Task 266 (#2605): Ontology__Writer__ManagedIdentityClientId — the BFF Signal / Decision Record writer's own UAMI.
        Output("from-h2a-output:ontology_writer_client_id", HandlerIds.H2a, nameof(InterStepState.OntologyWriterClientId), r => r.InterStepState.OntologyWriterClientId),
        // T258 (204e-F6): the stamp BFF's own public URL, PublicConfig__BffUrl — derived from H2a's App Service name
        // with the one derivation H9 records as BffApiUrl (StampBffUrl), so H4b needs nothing from H9 (which runs after it).
        new("from-h2a-output:bff_url", "bff_url", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.AppServiceName)} ({HandlerIds.H2a} output) as https://{{name}}.azurewebsites.net",
            r => string.IsNullOrWhiteSpace(r.InterStepState.AppServiceName) ? null : StampBffUrl.Production(r.InterStepState.AppServiceName)),
        // ISS-022 (plan D36): keyless SignalR on a stamp — read by `required: false` entries, so a stamp whose SignalR
        // is not deployed (no host name) writes neither setting and the BFF keeps its Null-Object delivery service. An explicit
        // signalrEnabled = "false" writes the switch as "false": an upgrade keeps the existing app settings (#4645).
        new("from-h2a-output:signalr_msi_connection_string", "signalr_msi_connection_string", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.SignalRHostName)} + InterStepState.{nameof(InterStepState.MiClientId)} ({HandlerIds.H2a} outputs) as a managed-identity connection string",
            r => StampSignalRConnection.ManagedIdentityConnectionString(r.InterStepState.SignalRHostName, r.InterStepState.MiClientId)),
        new("from-h2a-output:signalr_enabled", "signalr_enabled", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.SignalRHostName)} ({HandlerIds.H2a} output) — \"true\" when SignalR was deployed, \"false\" when intake '{H2aBicepInfraDeployHandler.SignalREnabledParameterKey}' is false",
            r => StampSignalRConnection.EnabledValue(r.InterStepState.SignalRHostName,
                r.Parameters.NonSecret.TryGetValue(H2aBicepInfraDeployHandler.SignalREnabledParameterKey, out var sent) ? sent : null)),
        // eBilling (#2232 / #1915): every eBilling source resolves ONLY when H2a deployed eBilling (InterStepState.EbillingDeployed)
        // and is null otherwise; the manifest entries are `required: false`, so a stamp without eBilling writes none of them
        // (the ISS-022 SignalR pattern) and the BFF keeps Ebilling:Enabled at its default false. The exception is an explicit
        // ebillingEnabled = "false": an upgrade keeps the existing app settings, so the run writes both switches as "false".
        // Ebilling:Enabled is the BFF's one flag for the whole capability, so the store and endpoint settings may stay. On an eBilling stamp H4b
        // writes them only after its step (5b) has set up the Content Understanding defaults and analyzers in the same run.
        new("from-h2a-output:ebilling_file_store_blob_endpoint", "ebilling_file_store_blob_endpoint", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.EbillingFileStoreBlobEndpoint)} ({HandlerIds.H2a} output), only when eBilling was deployed",
            r => EbillingSettings.WhenDeployed(r, r.InterStepState.EbillingFileStoreBlobEndpoint)),
        new("from-h2a-output:content_understanding_endpoint", "content_understanding_endpoint", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.ContentUnderstandingEndpoint)} ({HandlerIds.H2a} output), only when eBilling was deployed",
            r => EbillingSettings.WhenDeployed(r, r.InterStepState.ContentUnderstandingEndpoint)),
        new("from-h2a-output:ebilling_enabled", "ebilling_enabled", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.EbillingDeployed)} ({HandlerIds.H2a} output) — \"true\" when eBilling was deployed, \"false\" when intake '{IntakeParameterCatalog.EbillingEnabled}' is \"false\"",
            r => EbillingSettings.WhenDeployed(r, "true") ?? EbillingSettings.WhenTurnedOff(r)),
        // HARD RULE: the reconcile job deletes blobs (DEF-044 open) — an eBilling stamp gets "false", never "true".
        new("from-h2a-output:ebilling_stored_file_reconcile_enabled", "ebilling_stored_file_reconcile_enabled", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.EbillingDeployed)} ({HandlerIds.H2a} output) — always \"false\" when eBilling was deployed (DEF-044) or intake '{IntakeParameterCatalog.EbillingEnabled}' is \"false\"",
            r => EbillingSettings.WhenDeployed(r, "false") ?? EbillingSettings.WhenTurnedOff(r)),
        // EB-D-164: production stamps scan (customer.bicep enables Defender when environmentName == 'prod'); absent = scanning on
        // in the BFF. Only a non-prod eBilling stamp, which has no scanning, is told "false".
        new("from-h2a-output:ebilling_malware_scanning_enabled", "ebilling_malware_scanning_enabled", HandlerIds.H2a,
            $"InterStepState.{nameof(InterStepState.EbillingDeployed)} ({HandlerIds.H2a} output) + intake '{IntakeParameterCatalog.EnvironmentName}' — \"false\" only on a non-prod eBilling stamp",
            r => EbillingSettings.WhenDeployed(r, EbillingSettings.IsProduction(r) ? null : "false")),
        Output("from-h3-output:bff_app_client_id", HandlerIds.H3, nameof(InterStepState.BffAppRegId), r => r.InterStepState.BffAppRegId),
        // T245b: the Dataverse environment URL — a plain app setting (it was a KV secret H4 could never
        // write: H5 runs after H4). H4b ← H5 in the DAG.
        Output("from-h5-output:dataverse_env_url", HandlerIds.H5, nameof(InterStepState.DataverseEnvUrl), r => r.InterStepState.DataverseEnvUrl),
        // eBilling (#2232): Finance__FileStore__TenantId is the environment's Dataverse ORGANIZATION id (H5's WhoAmI answer) — never
        // the Entra tenant. Only when eBilling was deployed (H2a output); H5 fails an eBilling stamp whose WhoAmI carried none.
        new("from-h5-output:ebilling_file_store_tenant_id", "ebilling_file_store_tenant_id", HandlerIds.H5,
            $"InterStepState.{nameof(InterStepState.DataverseOrganizationId)} ({HandlerIds.H5} output), only when InterStepState.{nameof(InterStepState.EbillingDeployed)} ({HandlerIds.H2a} output)",
            r => EbillingSettings.WhenDeployed(r, r.InterStepState.DataverseOrganizationId)),
        // T227c (G18): the customer's SPE container — a plain setting (EmailProcessing__DefaultContainerId,
        // Communication__ArchiveContainerId). It was a KV secret nothing could write (H8 runs after H4). H4b ← H8.
        Output("from-h8-output:spe_container_id", HandlerIds.H8, nameof(InterStepState.SpeContainerId), r => r.InterStepState.SpeContainerId),
        // R3 073 / A9: ExternalAccess:CustomerBusinessUnitId — the customer's own business unit (H10's "D"-format GUID); the BFF refuses
        // a non-GUID at startup and answers registration_owner_unconfigured without it. H4b ← H10 in the DAG.
        Output("from-h10-output:customer_business_unit_id", HandlerIds.H10, nameof(InterStepState.CustomerBusinessUnitId), r => r.InterStepState.CustomerBusinessUnitId),
        Intake("from-intake-parameter:tenant_id", IntakeParameterCatalog.TenantId),
        Intake("from-intake-parameter:container_type_id", IntakeParameterCatalog.ContainerTypeId),
        // T254: the OPTIONAL monthly OpenAI spend limit (G37) — read by a `required: false` entry, so a run without it
        // writes nothing (no limit).
        Intake("from-intake-parameter:openai_monthly_limit_usd", IntakeParameterCatalog.OpenAiMonthlyLimitUsd),
        // T238 (D-14): the run's own customerId — the POST /api/runs body field, validated there by
        // CustomerIdStandard. Read verbatim: no trim, no case change, no derivation (INCOMING-CUSTOMER-
        // RUNTIME-IDENTITY §1.1 — a second derivation is how two components end up with two spellings).
        new("from-intake-parameter:customer_id", "customer_id", null,
            "intake customerId (POST /api/runs body — run.CustomerId)", r => r.CustomerId),
        // T255 (INCOMING-141): the customer's workforce tenant ids — a LIST source (indexed entry
        // WorkforceIdentity__CustomerTenantIds). POST /api/runs stored the canonical JSON array; H4b re-applies
        // CustomerWorkforceTenantsRule before it resolves this, so a malformed stored value never reaches a slot.
        new("from-intake-parameter:customer_workforce_tenant_ids", "customer_workforce_tenant_ids", null,
            $"intake parameter '{IntakeParameterCatalog.CustomerWorkforceTenantIds}' (JSON array)",
            _ => null,
            r => CustomerWorkforceTenantsRule.ParseStored(
                r.Parameters.NonSecret.TryGetValue(IntakeParameterCatalog.CustomerWorkforceTenantIds, out var v) ? v : null)),
        // T186 follow-up (AiSearch allow-list): the indexes H2b built and verified on the stamp's own search service —
        // a LIST source (indexed entry AiSearch__AllowedIndexes). The BFF allows this list plus the active
        // sprk_aisearchindex rows (seeded by H12b, #3515). H4b ← H2b in the DAG.
        new("from-h2b-output:ai_search_index_names", "ai_search_index_names", HandlerIds.H2b,
            $"InterStepState.{nameof(InterStepState.AiSearchIndexNames)} ({HandlerIds.H2b} output)",
            _ => null,
            r => r.InterStepState.AiSearchIndexNames is { Count: > 0 } names ? names.ToArray() : null),
    ];

    /// <summary>Accepted sources, by source key (the part after the colon; ordinal).</summary>
    public static IReadOnlyDictionary<string, PerEnvSource> BySourceKey { get; } =
        Entries.ToDictionary(e => e.SourceKey, StringComparer.Ordinal);

    /// <summary>Every accepted source.</summary>
    public static IReadOnlyList<PerEnvSource> All => Entries;

    /// <summary>
    /// Looks up a full <c>per_env_source</c> expression. False when the source key is unknown
    /// OR the expression's origin prefix differs from the catalog's (a mislabelled origin is as
    /// wrong as an unknown key — it misstates which handler must run first).
    /// </summary>
    public static bool TryGet(string expression, out PerEnvSource source)
    {
        source = null!;
        if (string.IsNullOrWhiteSpace(expression)) return false;
        var colon = expression.IndexOf(':');
        if (colon < 0 || colon == expression.Length - 1) return false;
        var key = expression[(colon + 1)..];
        if (!BySourceKey.TryGetValue(key, out var found)) return false;
        if (!string.Equals(found.Expression, expression, StringComparison.Ordinal)) return false;
        source = found;
        return true;
    }

    private static PerEnvSource Output(string expression, string producer, string property, Func<ProvisioningRun, string?> resolve)
        => new(expression, KeyOf(expression), producer, $"InterStepState.{property} ({producer} output)", resolve);

    // Trimmed like H4 and H8 read the same intake values, so one stray space cannot make H4b's
    // app setting differ from the KV secret and the SPE container type.
    private static PerEnvSource Intake(string expression, string intakeKey)
        => new(expression, KeyOf(expression), null, $"intake parameter '{intakeKey}'",
            r => r.Parameters.NonSecret.TryGetValue(intakeKey, out var v) ? v?.Trim() : null);

    private static string KeyOf(string expression) => expression[(expression.IndexOf(':') + 1)..];

    /// <summary>The eBilling sources' gate: a value only on a run whose H2a deployed eBilling, or that turns eBilling off.</summary>
    private static class EbillingSettings
    {
        public static string? WhenDeployed(ProvisioningRun run, string? value)
            => run.InterStepState.EbillingDeployed == true && !string.IsNullOrWhiteSpace(value) ? value : null;

        /// <summary>"false" on a run whose intake says eBilling off (<see cref="EbillingIntakeRule"/>: exactly "false"); null when it says nothing.</summary>
        public static string? WhenTurnedOff(ProvisioningRun run)
            => run.Parameters.NonSecret.TryGetValue(IntakeParameterCatalog.EbillingEnabled, out var sent)
               && string.Equals(sent, "false", StringComparison.Ordinal) ? "false" : null;

        // The same test customer.bicep applies to enableMalwareScanning (environmentName == 'prod').
        public static bool IsProduction(ProvisioningRun run)
            => string.Equals(IntakeParameterCatalog.ResolveEnvironmentName(run.Parameters.NonSecret), "prod", StringComparison.Ordinal);
    }
}
