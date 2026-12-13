// -----------------------------------------------------------------------------
// AppConfigSeedModule.cs
//
// L2 CONTROL-PLANE DI composition for the H12b app-config seed handler
// (task 071 — wave Cp DAG-parallel with H12a).
//
// SCOPE:
//   - Bind AppConfigSeed:{DataverseRequestTimeout} options, with
//     ValidateOnStart (task 151, NFR-05 parity with task 142's
//     EnvVarValuesOptions wiring). Task 253 (G38) deleted the shell-out /
//     disk-path options (PwshExecutable, ScriptsDirectory, ManifestPath,
//     SeederTimeout, *ScriptFileName): nothing read them but H12b's manifest
//     hash, which now comes from H12a's ISeedManifestReader (embedded).
//   - Register the eleven IAppConfigSeeder instances (T186 L54 added the
//     record-type seeder, registered first). Task 151 (Wave G-5)
//     ported two of the four from PowerShellAppConfigSeeder shell-outs to
//     direct Dataverse Web API calls: DataverseWebApiDataGridSeeder +
//     DataverseWebApiWorkspaceLayoutSeeder. Task 152 (Wave G-5 Batch G-5B)
//     authored the remaining two as GREENFIELD C# seeders (no shell-out
//     predecessor ever existed for either): DataverseWebApiFieldMappingSeeder
//     + DataverseWebApiChartDefSeeder, replacing the DeferredAppConfigSeeder
//     no-op placeholders. FR-16's 4-scope delivery is now complete; zero
//     DeferredAppConfigSeeder registrations remain in this module.
//   - Register H12bAppConfigSeedHandler as Scoped (parity with H0/H0.5/H1/H2a
//     handler scoping).
//
// UNCONDITIONAL REGISTRATION (ADR-032):
//   Every registration below is UNCONDITIONAL — no feature-gate branch. If
//   a future wave feature-gates a SPECIFIC seeder scope, apply the
//   Null-Object kill-switch pattern (P1/P2/P3) to THAT scope's seeder, never
//   to the module itself. The DeferredAppConfigSeeder is NOT a feature-gate
//   — it is the intentional interim behavior for scopes without a repo
//   source (per task 004 §4b decision matrix).
//
// SPEC / ADR references:
//   - projects/customer-provisioning-orchestration-r1/spec.md §5.2 + D3/D8/D12:
//     Provisioning handlers register in L2 control-plane service, NOT the BFF.
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-16 (H12b
//     acceptance).
//   - ADR-010: Feature-module extension method keeps Program.cs additions to
//     a single new line (NFR-07 god-class ratchet). One
//     AddH12bAppConfigSeedHandler() call replaces four per-seeder + one
//     per-options + one per-handler registrations.
//   - ADR-032: Unconditional registration; feature-gates apply per-service
//     via Null-Object, never at the module boundary.
//   - design.md §4.1b: H12b classified Class A (pure .NET) — no
//     ProcessStartInfo/shell-out collaborator may remain (task 151 closes
//     that gap for the 2 real scopes; DeferredAppConfigSeeder was already
//     pure C#).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md §10):
//   H12b lives in L2 (not BFF) per spec §5.2 / D3 / D8 / D12; it consumes NO
//   AI-internal types (ADR-013 forcing-function rule — no IActionResolver,
//   IActionRunner, IOpenAiClient, IPlaybookService injection). It uses
//   IProvisioningRunRepository (task 037) + IHandlerEnqueuer (task 038) +
//   the local IAppConfigSeeder seam; no BFF-facade dependencies.
// -----------------------------------------------------------------------------

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AiSearchIndex;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>
/// DI registration for the H12b app-config seed handler + its eleven
/// per-scope <see cref="IAppConfigSeeder"/> dependencies. Composed behind a
/// single <see cref="AddH12bAppConfigSeedHandler"/> extension method to
/// minimize Program.cs edit surface (one new line) + avoid merge-conflict
/// pressure with sibling H12a task 070 (both handlers register in the same
/// Program.cs during wave Cp parallel execution).
/// </summary>
public static class AppConfigSeedModule
{
    /// <summary>Configuration section for app-config seed options.</summary>
    public const string ConfigSection = "AppConfigSeed";

    /// <summary>
    /// Registers <see cref="H12bAppConfigSeedHandler"/> + its eleven
    /// <see cref="IAppConfigSeeder"/> dependencies with the DI container.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="configuration">Configuration (reads the <c>AppConfigSeed</c> section).</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddH12bAppConfigSeedHandler(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Bind AppConfigSeed options with fail-fast startup validation (task
        // 151, NFR-05 parity with task 142's EnvVarValuesOptions wiring — a
        // misconfigured DataverseRequestTimeout fails the Worker at boot
        // rather than surfacing only on H12b's first dispatch).
        services.AddOptions<AppConfigSeedOptions>()
            .Bind(configuration.GetSection(ConfigSection))
            .Validate(o =>
            {
                o.Validate();
                return true;
            }, "AppConfigSeed options failed validation — see inner exception (Validate throws).")
            .ValidateOnStart();

        // Eleven seeder registrations — kept explicit (rather than reflection
        // / attribute-scanning) so the compile-time diff is visible: a new
        // scope is a new line here + a new AppConfigSeedScopes const.
        //
        // Order below matches the canonical dependency-free sequence documented
        // in task 004 §4b. Registration order is preserved through
        // IEnumerable<IAppConfigSeeder> resolution; the handler's aggregation
        // logic does not depend on order but the operator-visible outcome
        // ordering follows this list.

        // (0) Record types — T186 L54. FIRST: field-mapping (3) binds its profiles to
        // these sprk_recordtype_ref rows, and a new stamp has none until this runs.
        services.AddHttpClient(DataverseWebApiRecordTypeSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiRecordTypeSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiRecordTypeSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiRecordTypeSeeder>>()));

        // (0b) Reference data — ISS-039. Tier 1 product configuration (event types, agreement types,
        // triage categories) created with their fixed primary keys; drift is reported, never overwritten.
        // NOT independent (ISS-071): it runs AFTER record types (0), because sprk_emailupdatefield binds its
        // record type by logical name (a missing one leaves the row uncreated and reported), and BEFORE the
        // policies, because POL-COMMIT-BUDGET names two of its triage categories by id (a missing one makes
        // the policy seeder create that policy disabled).
        services.AddHttpClient(DataverseWebApiReferenceDataSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiReferenceDataSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiReferenceDataSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiReferenceDataSeeder>>()));

        // (1) DataGrid — task 151 (Wave G-5) ported from PowerShellAppConfigSeeder
        // (shell-out to scripts/seed-reconciliation-gridconfig.ps1, now
        // RETIRED + unregistered — see PowerShellAppConfigSeeder.cs) to a
        // pure Dataverse Web API port. Named HttpClient (parity with H7's
        // DataverseWebApiEnvVarValuesWriter fix — task 103 — typed-client
        // registration silently fails DI resolution for a ctor that doesn't
        // take HttpClient as its literal first parameter via AddHttpClient<T,U>()).
        services.AddHttpClient(DataverseWebApiDataGridSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiDataGridSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiDataGridSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiDataGridSeeder>>()));

        // (1b) Ontology worklist row — ISS-050 (#3379). The row the BFF Signal read route needs for the Console
        // Worklist; without it GET /api/v1/signals/worklist answers 503 until the first release. H12b runs after H9
        // (the script's ordering note (b) for a fresh environment). Independent of the other scopes.
        // One generic seeder, registered once per fixed-id row (#3426): the scope name and the definition are its only differences.
        services.AddHttpClient(DataverseWebApiFixedGridConfigSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiFixedGridConfigSeeder(
            scopeName: AppConfigSeedScopes.Worklist,
            definition: () => WorklistGridConfiguration.Embedded,
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiFixedGridConfigSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiFixedGridConfigSeeder>>()));

        // (1c) Ontology policies — #2300. The policies (and their versions) the stamp's nightly signal evaluator runs; created
        // enabled (owner decision 2026-11-30: on by default, DataverseWebApiPolicySeeder.PoliciesEnabledOnCreate) and owned by the restricted-content owner team H7c recorded (H12b runs after H7c through H9 <- H7c). Runs AFTER
        // reference data (0b): POL-COMMIT-BUDGET's rule names two triage categories by id, and is created disabled when either is missing (ISS-071).
        services.AddHttpClient(DataverseWebApiPolicySeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiPolicySeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiPolicySeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiPolicySeeder>>()));

        // (1d) External record Documents row — #3426 / D-51. The sprk_gridconfiguration row (286be8b4-...) the external SPA's
        // record template loads for every record's Documents section; only scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1
        // (Deploy-Release.ps1 Phase 2b) wrote it, so a stamp provisioned through L2 alone showed a load error and no Upload
        // (ACME, 2026-12-03). The same generic seeder as (1b) with this row's definition. Independent of the other scopes (the row
        // references no other seeded data; the BFF read side admits its id in ExternalAccessModule).
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiFixedGridConfigSeeder(
            scopeName: AppConfigSeedScopes.ExternalRecordDocuments,
            definition: () => ExternalRecordDocumentsGridConfiguration.Embedded,
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiFixedGridConfigSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiFixedGridConfigSeeder>>()));

        // (1e) External record Invoices row — #2960 / D-25. The sprk_gridconfiguration row (5697ed77-...) the external SPA's
        // record template loads for the Invoices section of a Project or Matter (the shared DataGrid reads its configuration). The same
        // generic seeder as (1b) and (1d) with this row's definition. Independent of the other scopes; the BFF read side admits
        // its id in ExternalAccessModule.
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiFixedGridConfigSeeder(
            scopeName: AppConfigSeedScopes.ExternalRecordInvoices,
            definition: () => ExternalRecordInvoicesGridConfiguration.Embedded,
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiFixedGridConfigSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiFixedGridConfigSeeder>>()));

        // (1f) External record Events row, #2960 / D-25. The sprk_gridconfiguration row (2783b41c-...) the external SPA loads for
        // the Events section of a Project, Matter or Work Assignment (the shared DataGrid reads its configuration). The same generic seeder as (1b), (1d) and (1e)
        // with this row's definition. Independent of the other scopes; the BFF read side admits its id in ExternalAccessModule.
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiFixedGridConfigSeeder(
            scopeName: AppConfigSeedScopes.ExternalRecordEvents,
            definition: () => ExternalRecordEventsGridConfiguration.Embedded,
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiFixedGridConfigSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiFixedGridConfigSeeder>>()));

        // (1g) Invoice Files row, #2960 / D-25. The sprk_gridconfiguration row (885658af-...) the external SPA loads for
        // the Files section of an Invoice (the shared DataGrid reads its configuration). The same generic seeder as (1b), (1d) and (1e)
        // with this row's definition. Independent of the other scopes; the BFF read side admits its id in ExternalAccessModule.
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiFixedGridConfigSeeder(
            scopeName: AppConfigSeedScopes.ExternalInvoiceFiles,
            definition: () => ExternalInvoiceFilesGridConfiguration.Embedded,
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiFixedGridConfigSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiFixedGridConfigSeeder>>()));


        // (2) System workspace layouts — task 151 (Wave G-5) ported from
        // PowerShellAppConfigSeeder (shell-out to
        // scripts/Deploy-SystemWorkspaceLayouts.ps1, now RETIRED +
        // unregistered) to a pure Dataverse Web API port (data half only —
        // see DataverseWebApiWorkspaceLayoutSeeder.cs file header for why the
        // schema half was intentionally not ported).
        services.AddHttpClient(DataverseWebApiWorkspaceLayoutSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiWorkspaceLayoutSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiWorkspaceLayoutSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiWorkspaceLayoutSeeder>>()));

        // (3) Field-mapping — task 152 (Wave G-5 Batch G-5B) GREENFIELD seeder,
        // replacing the retired DeferredAppConfigSeeder no-op (task 004 §4b row
        // 11 + §5b N3 delta). Upserts the default Matter->{Event, Invoice,
        // Report Card} attorney-matrix configuration per
        // docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md — see
        // DataverseWebApiFieldMappingSeeder.cs file header for the full
        // seed-content provenance + scope decision.
        services.AddHttpClient(DataverseWebApiFieldMappingSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiFieldMappingSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiFieldMappingSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiFieldMappingSeeder>>()));

        // (3b) Search-index catalog — #3515 (owner decision 2026-10-29 (B)). The four Semantic Search picker rows (files: Document;
        // records: Matter, Project, Invoice) on H2a's AiSearchEndpoint, for indexes H2b verified (InterStepState.AiSearchIndexNames),
        // owned by the Customer Configuration Owners team H7c recorded (FR-39); create-if-missing, drift reported, never overwritten.
        // Needs a stamp BFF whose allow-list is the union of settings and rows (#3515 Part A). Independent of the other scopes.
        // The catalog is a pure constant table; TryAdd keeps the Worker's own registration (H2b's) when present.
        services.TryAddSingleton<ICanonicalIndexCatalog, CanonicalIndexCatalog>();
        services.AddHttpClient(DataverseWebApiSearchIndexCatalogSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiSearchIndexCatalogSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiSearchIndexCatalogSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            catalog: sp.GetRequiredService<ICanonicalIndexCatalog>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiSearchIndexCatalogSeeder>>()));

        // (4) Chart-def — task 152 (Wave G-5 Batch G-5B) GREENFIELD seeder,
        // replacing the retired DeferredAppConfigSeeder no-op (task 004 §4b row
        // 13 + §5b N5 delta). Upserts the 4 "Upcoming To Dos" chart-def rows —
        // see DataverseWebApiChartDefSeeder.cs file header for the full
        // seed-content provenance + scope decision (the other ~15 live
        // chart-defs have no repo JSON mirror and are intentionally NOT
        // seeded by this task).
        services.AddHttpClient(DataverseWebApiChartDefSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiChartDefSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiChartDefSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiChartDefSeeder>>()));

        // (5) Docketing settings — spaarke-rules-engine-r1 task 304 (FR-15). The DK-SETTINGS policy (domain Docketing) and its version 1,
        // the body being content/docketing/settings/default-settings.json; created only where the stamp has no current version, owned by
        // the restricted-content owner team H7c recorded, read back. Registered LAST so no existing scope's order moves. Independent of
        // the other scopes (its own rows; it needs the Docketing options of the schema script, which the SpaarkeMaster solution carries).
        services.AddHttpClient(DataverseWebApiDocketingSettingsSeeder.HttpClientName);
        services.AddScoped<IAppConfigSeeder>(sp => new DataverseWebApiDocketingSettingsSeeder(
            httpClient: sp.GetRequiredService<IHttpClientFactory>().CreateClient(DataverseWebApiDocketingSettingsSeeder.HttpClientName),
            options: sp.GetRequiredService<IOptions<AppConfigSeedOptions>>(),
            logger: sp.GetRequiredService<ILogger<DataverseWebApiDocketingSettingsSeeder>>()));

        // The seed-manifest reader H12b hashes for its idempotency key — H12a's (task 253: the embedded manifest).
        // TryAdd: the Worker registers it for H12a first; this keeps the module self-contained without a duplicate.
        services.AddOptions<AiSeedChainOptions>();
        services.TryAddSingleton<ISeedManifestReader, EmbeddedSeedManifestReader>();

        // Handler — Scoped per IProvisioningHandler contract + parity with
        // IHandlerEnqueuer's Scoped registration + parity with H0/H0.5/H1/H2a
        // registrations in Program.cs.
        services.AddScoped<H12bAppConfigSeedHandler>();

        return services;
    }
}
