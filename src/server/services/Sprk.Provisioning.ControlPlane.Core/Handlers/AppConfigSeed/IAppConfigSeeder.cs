// -----------------------------------------------------------------------------
// IAppConfigSeeder.cs
//
// Abstraction over one app-config seed unit invoked by
// H12bAppConfigSeedHandler (task 071, wave Cp — DAG-parallel with H12a).
//
// PURPOSE:
//   Each app-config scope (DataGrid, field-mapping, workspace-layout,
//   chart-def) is one IAppConfigSeeder implementation. The handler
//   iterates the registered seeders in a fixed order + rolls up outcomes
//   into a single HandlerResult. Splitting per-scope isolates PS
//   shell-out logic behind a stable seam so:
//     - Unit tests swap in-memory fakes without touching pwsh.
//     - Future consolidation (moving each scope's records into
//       task-069's declarative manifest — see task 004 §4b migration
//       deltas N1/N2/N3/N5) is a per-seeder swap, not a handler
//       rewrite.
//
// SCOPE INVENTORY (task 004 §4b decision matrix; both DataverseWebApiX
// seeders now REAL as of task 151/152, Wave G-5 — DeferredAppConfigSeeder is
// RETIRED, zero remaining callers):
//   scope=data-grid            → DataverseWebApiDataGridSeeder (task 151 —
//                                DV-REST port of scripts/seed-reconciliation-
//                                gridconfig.ps1; PowerShellAppConfigSeeder
//                                retired/unregistered)
//   scope=workspace-layout     → DataverseWebApiWorkspaceLayoutSeeder (task
//                                151 — DV-REST port of scripts/Deploy-
//                                SystemWorkspaceLayouts.ps1's data half)
//   scope=field-mapping        → DataverseWebApiFieldMappingSeeder (task 152
//                                — GREENFIELD; no repo source ever existed,
//                                seed content ground-truthed live via MCP)
//   scope=chart-definition     → DataverseWebApiChartDefSeeder (task 152 —
//                                GREENFIELD; seeds the one chart-def family
//                                with a repo JSON mirror, "Upcoming To Dos")
//
// DESIGN REFS:
//   - .claude/adr/ADR-004-job-contract.md — idempotent + at-least-once safe
//   - .claude/adr/ADR-010-di-minimalism.md — seam earns keep: 4 real impls
//     (2 DV-REST ports + 2 greenfield DV-REST seeders, one per scope)
//   - projects/customer-provisioning-orchestration-r1/spec.md FR-16
//     (H12b app-config seed acceptance)
//   - projects/customer-provisioning-orchestration-r1/notes/ai-seed-drift-resolution-2026-08.md
//     §4b (app-config source-of-truth decision matrix) + §5b (N-deltas)
// -----------------------------------------------------------------------------

using System.Text.Json;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>
/// Contract for one app-config scope seed unit (DataGrid, field-mapping,
/// workspace-layout, chart-def). One instance per scope; handler iterates
/// the registered set in a fixed order.
/// </summary>
public interface IAppConfigSeeder
{
    /// <summary>
    /// Stable identifier for the scope this seeder owns (e.g.
    /// <c>data-grid</c>, <c>workspace-layout</c>). Matches the entry in
    /// <see cref="AppConfigSeedScopes"/> so grep across the codebase finds
    /// every reader/writer of the same scope name.
    /// </summary>
    string ScopeName { get; }

    /// <summary>
    /// Executes the seed unit against the target Dataverse environment.
    /// Implementations MUST return a structured
    /// <see cref="AppConfigSeederResult"/> — domain failures (script exit
    /// non-zero, expected records missing) yield <see cref="AppConfigSeederStatus.Failed"/>;
    /// scopes without a shipping repo source yield <see cref="AppConfigSeederStatus.Deferred"/>;
    /// only unexpected infrastructure faults (pwsh missing, cancellation)
    /// SHOULD throw.
    /// </summary>
    /// <param name="input">Per-invocation seed context (customer id, tenant id, target Dataverse URL).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AppConfigSeederResult> SeedAsync(
        AppConfigSeedInput input,
        CancellationToken cancellationToken);
}

/// <summary>
/// Non-secret invocation context passed to every <see cref="IAppConfigSeeder"/>.
/// Deliberately narrow — the seeders talk to Dataverse via existing PS scripts
/// which do their own <c>az account get-access-token</c> under the operator's
/// (or L2 App Service UAMI's) auth chain (ADR-028 MI-outbound rule).
/// </summary>
/// <param name="CustomerId">Cosmos partition key (§4D I3) — copied through to seeder script diagnostics.</param>
/// <param name="TenantId">Entra tenant id (§4D I1 — never a default fallback; handler enforces non-empty).</param>
/// <param name="TargetDataverseUrl">Target customer Dataverse env URL (e.g. <c>https://acme.crm.dynamics.com</c>).</param>
/// <param name="ReferenceDataPack">
/// The starter taxonomy pack the run selected (<c>referenceDataPack</c> intake key, already validated against
/// <c>IntakeParameterCatalog.AllowedReferenceDataPacks</c> by the handler). Read only by the reference-data seeder; defaults to
/// <c>none</c> so a caller that does not say seeds no taxonomy.
/// </param>
/// <param name="RestrictedContentOwnerTeamId">
/// #2300: the customer's restricted-content owner team (<c>InterStepState.RestrictedContentOwnerTeamId</c>, written by H7c, which runs
/// before H12b). Read only by the policies seeder, which owns the rows it creates by it and refuses to write without it; <c>null</c>
/// when the caller does not have one.
/// </param>
/// <param name="CustomerConfigurationOwnerTeamId">
/// #2429 / field-mapping design §13.3a FR-39: the customer's configuration owner team
/// (<c>InterStepState.CustomerConfigurationOwnerTeamId</c>, written by H7c, which runs before H12b). Read only by the field-mapping
/// and search-index catalog seeders, which own the rows they create by it and refuse to write without it; <c>null</c> when the
/// caller does not have one.
/// </param>
/// <param name="AiSearchEndpoint">
/// The stamp's own Azure AI Search endpoint (<c>InterStepState.AiSearchEndpoint</c>, H2a). Read only by the search-index catalog
/// seeder (each row's <c>sprk_endpoint</c>); <c>null</c> when the caller does not have one.
/// </param>
/// <param name="AiSearchIndexNames">
/// The indexes H2b built and verified on that service (<c>InterStepState.AiSearchIndexNames</c>). Read only by the search-index
/// catalog seeder, which refuses to seed a row for an index not in it; <c>null</c> when the caller does not have them.
/// </param>
public sealed record AppConfigSeedInput(
    string CustomerId,
    string TenantId,
    string TargetDataverseUrl,
    string ReferenceDataPack = IntakeParameterCatalog.NoReferenceDataPack,
    string? RestrictedContentOwnerTeamId = null,
    string? CustomerConfigurationOwnerTeamId = null,
    string? AiSearchEndpoint = null,
    IReadOnlyList<string>? AiSearchIndexNames = null);

/// <summary>
/// Well-known scope names used by <see cref="IAppConfigSeeder.ScopeName"/>.
/// Constants (not enum) so grep across the codebase finds every string
/// literal + so a future manifest-declared scope (from task 069's manifest
/// when app-config entries land) can extend the set without an enum change.
/// </summary>
public static class AppConfigSeedScopes
{
    /// <summary>
    /// Platform record-type registry (<c>sprk_recordtype_ref</c>). Seeded by
    /// <see cref="DataverseWebApiRecordTypeSeeder"/> before field-mapping, whose
    /// profiles bind to these rows (T186 L54).
    /// </summary>
    public const string RecordType = "record-type";

    /// <summary>
    /// Tier 1 product-configuration reference tables with fixed primary keys (<c>sprk_eventtype_ref</c>,
    /// <c>sprk_agreementtype</c>, <c>sprk_triagecategory</c>, the hard-coded grid configurations, and since ISS-071 the
    /// configuration rows listed in <see cref="ReferenceDataSet.TableNames"/>). Seeded by
    /// <see cref="DataverseWebApiReferenceDataSeeder"/>: create-if-missing by id, drift reported, never overwritten (ISS-039).
    /// </summary>
    public const string ReferenceData = "reference-data";

    /// <summary>
    /// DataGrid configurations (<c>sprk_gridconfiguration</c>). Wraps
    /// <c>scripts/seed-reconciliation-gridconfig.ps1</c>. See task 004
    /// §4b row 10 for the drift-resolution rationale.
    /// </summary>
    public const string DataGrid = "data-grid";

    /// <summary>
    /// The ontology worklist row (<c>sprk_gridconfiguration</c> <c>...5010</c>, ISS-050) the BFF Signal read route needs.
    /// Seeded by <see cref="DataverseWebApiFixedGridConfigSeeder"/> from <c>config/worklist.gridconfiguration.json</c>:
    /// create, update on drift, read back (the port of <c>scripts/Apply-WorklistGridConfiguration.ps1</c>).
    /// </summary>
    public const string Worklist = "worklist";

    /// <summary>
    /// The external record Documents row (<c>sprk_gridconfiguration</c> <c>286be8b4-f96f-4d5a-b1d5-82fd83ca9693</c>, #3426 / D-51) the
    /// external SPA's record template loads for every record's Documents section. Seeded by
    /// <see cref="DataverseWebApiFixedGridConfigSeeder"/> from <c>config/external-record-documents.gridconfiguration.json</c>
    /// (only its <c>configJson</c> member is written): create, update on drift, read back (the port of
    /// <c>scripts/Apply-ExternalRecordDocumentsGridConfiguration.ps1</c>).
    /// </summary>
    public const string ExternalRecordDocuments = "external-record-documents";

    /// <summary>
    /// The external record Invoices row (<c>sprk_gridconfiguration</c> <c>5697ed77-9be7-431d-b786-ee03d2040e7d</c>, #2960 / D-25) the
    /// external SPA's record template loads for the Invoices section of a Project or Matter. Seeded by
    /// <see cref="DataverseWebApiFixedGridConfigSeeder"/> from <c>config/external-record-invoices.gridconfiguration.json</c>
    /// (only its <c>configJson</c> member is written): create, update on drift, read back (the port of
    /// <c>scripts/Apply-ExternalRecordInvoicesGridConfiguration.ps1</c>).
    /// </summary>
    public const string ExternalRecordInvoices = "external-record-invoices";

    /// <summary>
    /// The external record Events row (<c>sprk_gridconfiguration</c> <c>2783b41c-d54c-43e2-82f4-52d2d18ca5fa</c>, #2960 / D-25) the external SPA loads for the Events section of a Project, Matter or Work Assignment.
    /// Seeded by <see cref="DataverseWebApiFixedGridConfigSeeder"/> from <c>config/external-record-events.gridconfiguration.json</c> (only its
    /// <c>configJson</c> member is written): create, update on drift, read back (the port of
    /// <c>scripts/Apply-ExternalRecordEventsGridConfiguration.ps1</c>).
    /// </summary>
    public const string ExternalRecordEvents = "external-record-events";

    /// <summary>
    /// The invoice Files row (<c>sprk_gridconfiguration</c> <c>885658af-2ab9-4bd2-be7b-df002ca214b8</c>, #2960 / D-25) the external SPA loads for the Files section of an Invoice.
    /// Seeded by <see cref="DataverseWebApiFixedGridConfigSeeder"/> from <c>config/external-invoice-files.gridconfiguration.json</c> (only its
    /// <c>configJson</c> member is written): create, update on drift, read back (the port of
    /// <c>scripts/Apply-ExternalInvoiceFilesGridConfiguration.ps1</c>).
    /// </summary>
    public const string ExternalInvoiceFiles = "external-invoice-files";

    /// <summary>
    /// The ontology policies (<c>sprk_policy</c> + <c>sprk_policyversion</c>, #2300) the stamp's nightly signal evaluator runs: the three
    /// definition files <c>config/do-lane.policies.json</c>, <c>config/know-promotion.policies.json</c>, <c>config/intake-approval.policies.json</c>.
    /// Seeded by <see cref="DataverseWebApiPolicySeeder"/> (the port of <c>scripts/Apply-DoLanePolicies.ps1</c> with
    /// <c>-CustomerBusinessUnit</c>): created enabled (see <see cref="DataverseWebApiPolicySeeder.PoliciesEnabledOnCreate"/>) and owned by the restricted-content owner team, versions immutable, read back.
    /// </summary>
    public const string Policies = "policies";

    /// <summary>
    /// System workspace layouts (<c>sprk_workspacelayout</c>, <c>sprk_issystem=true</c>).
    /// Wraps <c>scripts/Deploy-SystemWorkspaceLayouts.ps1</c>. See task 004
    /// §4b row 12 for the verbatim-reuse rationale.
    /// </summary>
    public const string WorkspaceLayout = "workspace-layout";

    /// <summary>
    /// Field-mapping profiles + rules (<c>sprk_fieldmappingprofile</c> +
    /// <c>sprk_fieldmappingrule</c>). Seeded by the GREENFIELD
    /// <see cref="DataverseWebApiFieldMappingSeeder"/> (task 152 — no repo
    /// source ever existed for this scope; see that class's file header).
    /// FR-39 (#2429): rows it creates are owned by the Customer Configuration Owners team.
    /// </summary>
    public const string FieldMapping = "field-mapping";

    /// <summary>
    /// The Semantic Search index picker's catalog (<c>sprk_aisearchindex</c>, #3515, owner decision 2026-10-29 (B)): four rows (the files
    /// index for documents; the records index for matters, projects and invoices), owned by the Customer Configuration Owners team.
    /// Seeded by <see cref="DataverseWebApiSearchIndexCatalogSeeder"/>: create-if-missing, drift reported, never overwritten. The
    /// rows add to the BFF's allow-list (settings plus rows); they never narrow it.
    /// </summary>
    public const string SearchIndexCatalog = "search-index-catalog";

    /// <summary>
    /// Chart definitions (<c>sprk_chartdefinition</c>). Seeded by the
    /// GREENFIELD <see cref="DataverseWebApiChartDefSeeder"/> (task 152 —
    /// the "Upcoming To Dos" family, the only one with a repo JSON mirror;
    /// see that class's file header for the documented scope decision).
    /// </summary>
    public const string ChartDefinition = "chart-definition";

    /// <summary>
    /// The Docketing settings policy (<c>sprk_policy</c> <c>DK-SETTINGS</c>, <c>sprk_domain</c> = Docketing, plus its version 1,
    /// spaarke-rules-engine-r1 task 304): the body is <c>content/docketing/settings/default-settings.json</c>. Seeded by
    /// <see cref="DataverseWebApiDocketingSettingsSeeder"/>: created only where the stamp has no current version, owned by the
    /// restricted-content owner team, read back; an existing tenant's settings are never overwritten.
    /// </summary>
    public const string DocketingSettings = "docketing-settings";
}

/// <summary>
/// Outcome of a single <see cref="IAppConfigSeeder.SeedAsync"/> invocation.
/// Mirrors the shape of <see cref="SubscriptionReadiness.SubscriptionReadinessCheckResult"/>
/// so a future migration to a unified seeder contract is trivial.
/// </summary>
/// <param name="Status">
/// <see cref="AppConfigSeederStatus.Ok"/> when the seed succeeded (or was an
/// idempotent no-op inside the underlying script); <see cref="AppConfigSeederStatus.Deferred"/>
/// when the scope has no shipping repo source yet + is intentionally
/// skipped (surfaces to operator log without failing the run);
/// <see cref="AppConfigSeederStatus.Failed"/> on a domain failure the
/// operator must resolve.
/// </param>
/// <param name="Diagnostic">
/// Human-readable diagnostic. On <see cref="AppConfigSeederStatus.Failed"/>
/// MUST cite BOTH the observed state (script exit code, stderr tail) AND
/// the remediation path so the operator can resolve without further probing.
/// On <see cref="AppConfigSeederStatus.Deferred"/> MUST cite the drift
/// resolution note reference so the operator understands this is intentional.
/// </param>
/// <param name="Evidence">
/// Optional structured evidence (stdout snippet, per-row summary counts).
/// Written to <see cref="Models.GateEntry.Evidence"/> so the operator sees
/// raw diagnostic without pulling logs. May be <c>null</c>.
/// </param>
public sealed record AppConfigSeederResult(
    AppConfigSeederStatus Status,
    string Diagnostic,
    JsonElement? Evidence)
{
    /// <summary>Convenience factory for the happy-path outcome.</summary>
    public static AppConfigSeederResult Ok(string diagnostic, JsonElement? evidence = null)
        => new(AppConfigSeederStatus.Ok, diagnostic, evidence);

    /// <summary>Convenience factory for the interim-Deferred outcome (no repo source yet).</summary>
    public static AppConfigSeederResult Deferred(string diagnostic)
        => new(AppConfigSeederStatus.Deferred, diagnostic, null);

    /// <summary>Convenience factory for a domain failure (script exit non-zero, records missing).</summary>
    public static AppConfigSeederResult Failed(string diagnostic, JsonElement? evidence = null)
        => new(AppConfigSeederStatus.Failed, diagnostic, evidence);
}

/// <summary>
/// Outcome status of a single <see cref="IAppConfigSeeder.SeedAsync"/>
/// invocation.
/// </summary>
public enum AppConfigSeederStatus
{
    /// <summary>Seed succeeded (or was an idempotent no-op inside the underlying script).</summary>
    Ok = 1,

    /// <summary>
    /// Scope has no shipping repo source yet + is intentionally skipped.
    /// Handler rolls Deferred results into a Success outcome with a
    /// diagnostic listing the deferred scopes; does NOT fail the run.
    /// </summary>
    Deferred = 2,

    /// <summary>
    /// Domain failure the operator must resolve (script exit non-zero,
    /// expected records missing, connectivity fault). Handler classifies
    /// as <see cref="FailureClass.Resumable"/> — every wrapped script is
    /// upsert-safe (existence-check-then-insert or PATCH) so re-invocation
    /// after operator remediation is safe.
    /// </summary>
    Failed = 3,
}
