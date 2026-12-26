// -----------------------------------------------------------------------------
// DataverseWebApiFieldMappingSeeder.cs
//
// Production IAppConfigSeeder implementation for the FieldMapping scope
// (task 152, Wave G-5 Batch G-5B — H12b GREENFIELD seeder, not a port).
// Replaces the DeferredAppConfigSeeder no-op that previously covered this
// scope (task 004 §4b row 11 + §5b N3 delta) with a real Dataverse Web API
// upsert of the Spaarke Field Mapping Framework's default attorney-matrix
// configuration.
//
// WHY GREENFIELD (not a script port): DS-4 §3 confirmed field-mapping had
// NO shipping repo source of ANY kind (not even a pwsh script) — unlike the
// sibling DataGrid/WorkspaceLayout scopes task 151 ported. DS-1b §1's H12b
// row: "Must be authored from scratch anyway under every option; author
// directly as C# seeders, zero double-work."
//
// SEED CONTENT SOURCE (per the POML's escalation trigger — "if the default
// content is NOT clearly specified anywhere ... STOP and escalate" — it IS
// clearly specified here, so no escalation was needed):
//   docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md ("the initial
//   Matter→{Event, Invoice, Report Card} attorney-matrix configuration")
//   + docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md "Worked Example" section
//   (names the exact 8 Matter→Event Copy rules + documents the Invoice/
//   Report Card field-name divergence) + the same guide's "Seeding
//   programmatically" section (documents the exact @odata.bind nav-property
//   names this seeder uses). Every field name below was additionally
//   ground-truthed live against spaarkedev1 via the Dataverse MCP
//   (`describe('tables/sprk_matter')`, `tables/sprk_event`,
//   `tables/sprk_invoice`, `tables/sprk_reportcard`,
//   `tables/sprk_fieldmappingprofile`, `tables/sprk_fieldmappingrule`,
//   `tables/sprk_recordtype_ref`) AND against the 3 live, Active profiles +
//   their live rule rows (read_query against sprk_fieldmappingprofile /
//   sprk_fieldmappingrule) — the seed data below is a literal, verified
//   mirror of what is live today, not an invented approximation.
//
// SCOPE (ISS-071 / #3755, re-read from spaarkedev1 2026-12-05): the six ACTIVE attorney-matrix profiles dev holds are seeded —
// Matter→{Event, Invoice, Report Card} (task 152) and Matter→Project, Project→Matter, Matter→Work Assignment (ISS-071). Task 152
// left Work Assignment out because dev's profile then had 1 rule; dev now holds the full 8 (field-mapping-server-write-path-r1
// seeded Matter→Project 2026-10-22 and Project→Matter 2026-11-06, owner-approved). Dev's first Work Assignment rule still
// carries a stale name ("... -> sprk_assignedtoattorney1") over its real target sprk_assignedattorney1; the seed copies the
// target, and names every rule from its data. Dev's INACTIVE profiles (the FMSWP-0xx live checks and the SRFR-084 cascade UAT)
// are test scaffolding and are not seeded. Every profile's source is its own SourceEntityLogicalName (Project→Matter's is
// sprk_project); all targets of the three ISS-071 profiles are Assigned-To columns of the target table, so they are One-time.
//
// WHY IN-CODE, NOT AN EMBEDDED JSON RESOURCE (unlike the sibling task 151
// seeders): DataGrid/WorkspaceLayout each mirror an EXISTING external
// source-of-truth file (a shared-lib config JSON / scripts/system-
// layouts.json) that could independently drift from the seeder, so
// embedding a copy at build time keeps them in sync. Field-mapping has NO
// existing external source-of-truth artifact — the content below, ground-
// truthed directly against live Dataverse via MCP, IS the source of truth
// for this scope. Representing it as static C# data (rather than inventing
// a parallel JSON file with no other consumer) avoids an unnecessary extra
// artifact per CLAUDE.md §11 (extend, don't multiply near-duplicate
// mechanisms) while keeping the same "author directly as C# seeders" DS-1b
// directive.
//
// UPSERT SEMANTICS: profile-level and rule-level are both find-then-skip-if-
// found (parity with the sibling DataverseWebApiWorkspaceLayoutSeeder's
// default no-refresh behavior, NOT DataGrid's always-refresh behavior) —
// these are admin-authored config records per the Field Mapping Admin
// Guide ("the native form is the supported human path"); a customer admin
// may extend the seeded defaults (add more rules, tweak execution order),
// and a re-run of this seeder (e.g. on an idempotency retry) must never
// clobber that. When no profile has the seed's name but the source/target
// pair already has an ACTIVE profile with a blank Purpose Key (a renamed
// seed row, or the customer's own), nothing is created for that pair: the BFF applies the oldest active
// profile, so a second one's rules would do nothing (#4683). That profile is
// left as it is — no rules, no owner — and named in the result with its
// owner. If neither is found: POST a new profile bound via
// sprk_SourceRecordType@odata.bind / sprk_TargetRecordType@odata.bind to
// the resolved sprk_recordtype_ref rows, then POST each of its rules bound
// via sprk_FieldMappingProfile@odata.bind (exact casing per the admin
// guide's ground-truthed seeding recipe — Dataverse nav-property binds are
// case-sensitive).
//
// FK PRE-REQUISITE (fail-loud, not silently skipped): a profile cannot be
// created until BOTH its source and target entities have a row in
// sprk_recordtype_ref (docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md
// Troubleshooting: "No sprk_recordtype_ref row exists for the source and/or
// target entity ... this happened for Report Card during initial seeding").
// This seeder does NOT create missing sprk_recordtype_ref rows itself (that
// is core reference-data schema-adjacent seeding out of this scope's
// declared 2-file surface, and every consumer of the entity — RegardingResolver,
// the ADR-024 resolver ecosystem — needs those rows to exist regardless of
// field-mapping) — a missing row returns AppConfigSeederResult.Failed with a
// diagnostic naming the exact remediation from the admin guide.
//
// OWNER (FR-39, #2429; field-mapping-server-write-path-r1 design §13.3a): every row this seeder CREATES is owned by the
// customer's memberless "Spaarke Customer Configuration Owners" team, whose id H7c verified and recorded in
// InterStepState.CustomerConfigurationOwnerTeamId (H12b runs after H7c through H9). The seeder never resolves the team itself.
//   - The owner is set ON THE CREATE (ownerid@odata.bind -> /teams(<id>)); never create-then-assign, so no row is ever owned by
//     the provisioning identity.
//   - A missing or non-GUID team id fails the scope closed before anything is read or written.
//   - Each created row's owner is read back; a different owner fails the scope (no retry under another owner). Any read-back
//     that does not verify the row (another owner, an unreadable owner, a missing row, a GET that fails or throws) DELETES every
//     row this run created (rules before their profile) before failing: a resume would otherwise find the unverified row as an
//     existing one and pass without verifying it was created as intended. When a delete fails, the scope fails naming the rows left, which an operator must
//     delete or re-own before resuming (fail closed).
//     Known limit: a cancellation of the run (its token) propagates without deleting; a row created just before it is
//     unverified, and a resume finds it as an existing row (and re-owns it if its owner is not the team).
//   - An existing row owned by anyone else is RE-OWNED to the team (design §13.3a "an existing row whose owner is not the team is
//     reassigned to it"; owner decision 2026-12-01): a conditional PATCH (If-Match: *, so it never creates a row) whose body is the
//     owner bind alone, so no other column of an existing row is ever written; then its owner is read back. Rows owned by the root
//     or the provisioning identity are not readable by users of the customer's business units (#2399), which is why they are
//     re-owned rather than reported. A failed re-own or read-back fails the scope (nothing is deleted: the row is not this run's);
//     a resume re-owns it again. Every row the lookup matches is checked, not only the first; each re-owned row is named in the
//     result.
//   - A profile found only by its source/target pair (#4683) is NOT re-owned: it can be one the customer made. Its owner is
//     reported when it is not the team (design §13.3a "at least reported as drift").
//
// AUTH: DefaultAzureCredential pinned to the L2 UAMI — same DAG-position
// rationale as the sibling task 151 seeders (H12b runs after H10 in
// design.md's handler DAG, so the UAMI is already a registered Dataverse
// Application User).
//
// NOT under test in the CI unit suite for the credential-acquisition path
// itself (real DefaultAzureCredential chain) — DataverseWebApiFieldMappingSeederTests
// injects a fake TokenCredential via the internal test-seam constructor,
// never Mock&lt;HttpMessageHandler&gt; (banned per ADR-038/testing.md).
// -----------------------------------------------------------------------------

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>
/// <see cref="IAppConfigSeeder"/> implementation that upserts (create-if-missing,
/// skip-if-present) the default Spaarke Field Mapping Framework attorney-matrix
/// configuration — 6 <c>sprk_fieldmappingprofile</c> rows (Matter→Event,
/// Matter→Invoice, Matter→Report Card, Matter→Project, Project→Matter,
/// Matter→Work Assignment) and their Copy rules — via direct
/// Dataverse Web API calls.
/// </summary>
public sealed class DataverseWebApiFieldMappingSeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls.</summary>
    public const string HttpClientName = "H12b.DataverseWebApiFieldMappingSeeder";

    private const string ODataVersion = "4.0";
    private const string MatterLogicalName = "sprk_matter";
    private const string Api = "/api/data/v9.2/";
    private const string OwnerTeamLabel = "Customer Configuration Owners team";

    // T186 L40: single-valued navigation-property names, exactly as $metadata spells them (ReferencingEntity-
    // NavigationPropertyName, verified on spaarkedev1 2026-10-16). A bind's name is case-sensitive: the lowercase
    // "sprk_sourcerecordtype@odata.bind" is refused with 400, so every profile POST of a new stamp failed.
    internal const string SourceRecordTypeBind = "sprk_SourceRecordType@odata.bind";
    internal const string TargetRecordTypeBind = "sprk_TargetRecordType@odata.bind";

    /// <summary><c>sprk_fieldmappingrule.sprk_targetfieldtype</c> "Lookup" (its own option set: 100000000-based).</summary>
    internal const int TargetFieldTypeLookup = 100000001;

    /// <summary><c>sprk_fieldmappingrule.sprk_syncmode</c> "One-time" (0).</summary>
    internal const int SyncModeOneTime = 0;

    /// <summary><c>sprk_fieldmappingrule.sprk_syncmode</c> "Manual Refresh" (1): the value a push selects.</summary>
    internal const int SyncModeManualRefresh = 1;

    // field-mapping-server-write-path-r1 task 040 (DI-003 / #2181; fix round 1, one Assigned-To classifier): every seeded rule is
    // written with an EXPLICIT sync mode, never the column's default, and the value follows the rule's class:
    //   - Assigned-To: the target column is listed for the target table in the BFF's access registry
    //     (MembershipOptions.AccessConferringRoles, seeded from MembershipOptionsDefaults.CanonicalAccessConferringRegistry).
    //     One-time (0): a push applies such a rule only to a request that opts in (includeAssignedTo), whatever its value, and
    //     the sync-mode script gives the same class 0.
    //   - Display copy (task 032b-1): an Assigned-style column that confers no access (MembershipOptionsDefaults.DisplayCopyColumns,
    //     the invoice's attorney and paralegal columns). One-time (0): the push never writes one, whatever its value.
    //   - Plain data: anything else. Manual Refresh (1), so an ordinary push refreshes it.
    // This project cannot reference the BFF, so the value is stated per profile; the ArchTest
    // FieldMappingSeederSyncModeClassTests asks the BFF's classifier (PushRuleSelection.AssignedToColumnsOf) about every seeded
    // rule and fails when a value disagrees with the class.

    /// <summary>
    /// The eight same-name attorney-matrix Copy rules of the Matter→Project, Project→Matter and Matter→Work Assignment profiles
    /// (ISS-071): each table carries the eight columns under Matter's names. Declared before <see cref="SeedProfiles"/>, which
    /// reads it (static fields initialize in textual order).
    /// </summary>
    private static readonly IReadOnlyList<FieldMappingRuleSeedItem> AttorneyMatrixSameNameRules = new[]
    {
        new FieldMappingRuleSeedItem("sprk_assignedattorney1", "sprk_assignedattorney1", 1),
        new FieldMappingRuleSeedItem("sprk_assignedattorney2", "sprk_assignedattorney2", 2),
        new FieldMappingRuleSeedItem("sprk_assignedparalegal1", "sprk_assignedparalegal1", 3),
        new FieldMappingRuleSeedItem("sprk_assignedparalegal2", "sprk_assignedparalegal2", 4),
        new FieldMappingRuleSeedItem("sprk_assignedlawfirm1", "sprk_assignedlawfirm1", 5),
        new FieldMappingRuleSeedItem("sprk_assignedlawfirm2", "sprk_assignedlawfirm2", 6),
        new FieldMappingRuleSeedItem("sprk_assignedtoexternal", "sprk_assignedtoexternal", 7),
        new FieldMappingRuleSeedItem("sprk_assignedtointernal", "sprk_assignedtointernal", 8),
    };

    /// <summary>
    /// The default attorney-matrix profiles this seeder maintains. Ground-truthed
    /// live against spaarkedev1's Active sprk_fieldmappingprofile +
    /// sprk_fieldmappingrule rows (see file header). Exposed <c>internal</c> for
    /// direct unit testing.
    /// </summary>
    internal static readonly IReadOnlyList<FieldMappingProfileSeedItem> SeedProfiles = new[]
    {
        new FieldMappingProfileSeedItem(
            ProfileName: "Matter to Event (Attorney Matrix)",
            SourceEntityLogicalName: MatterLogicalName,
            TargetEntityLogicalName: "sprk_event",
            // Every target is an Assigned-To column of sprk_event in the registry.
            RuleSyncMode: SyncModeOneTime,
            Rules: new[]
            {
                new FieldMappingRuleSeedItem("sprk_assignedattorney1", "sprk_assignedattorney1", 1),
                new FieldMappingRuleSeedItem("sprk_assignedattorney2", "sprk_assignedattorney2", 2),
                new FieldMappingRuleSeedItem("sprk_assignedparalegal1", "sprk_assignedparalegal1", 3),
                new FieldMappingRuleSeedItem("sprk_assignedparalegal2", "sprk_assignedparalegal2", 4),
                new FieldMappingRuleSeedItem("sprk_assignedlawfirm1", "sprk_assignedlawfirm1", 5),
                new FieldMappingRuleSeedItem("sprk_assignedlawfirm2", "sprk_assignedlawfirm2", 6),
                new FieldMappingRuleSeedItem("sprk_assignedtoexternal", "sprk_assignedtoexternal", 7),
                new FieldMappingRuleSeedItem("sprk_assignedtointernal", "sprk_assignedtointernal", 8),
            }),
        new FieldMappingProfileSeedItem(
            ProfileName: "Matter to Invoice (Attorney Matrix)",
            SourceEntityLogicalName: MatterLogicalName,
            TargetEntityLogicalName: "sprk_invoice",
            // Every target is a DISPLAY COPY (field-mapping-server-write-path-r1 task 032b-1, UAC-r2 U3 (c)): not in the access
            // registry, confers no access, mapped at create only and never pushed (the BFF's push skips it whatever its sync
            // mode). One-time keeps the data in step with that.
            RuleSyncMode: SyncModeOneTime,
            Rules: new[]
            {
                // Invoice renames attorney/paralegal fields; has NO law-firm field
                // and NO external/internal field at all (verified via MCP
                // describe('tables/sprk_invoice') — those 4 rules are correctly
                // omitted, not mapped to something that doesn't exist).
                new FieldMappingRuleSeedItem("sprk_assignedattorney1", "sprk_assignedtoattorney1", 1),
                new FieldMappingRuleSeedItem("sprk_assignedattorney2", "sprk_assignedtoattorney2", 2),
                new FieldMappingRuleSeedItem("sprk_assignedparalegal1", "sprk_assignedtoparalegal1", 3),
                new FieldMappingRuleSeedItem("sprk_assignedparalegal2", "sprk_assignedtoparalegal2", 4),
            }),
        new FieldMappingProfileSeedItem(
            ProfileName: "Matter to Report Card (Attorney Matrix)",
            SourceEntityLogicalName: MatterLogicalName,
            TargetEntityLogicalName: "sprk_reportcard",
            // The registry lists no sprk_reportcard column (its "assigned" columns confer no access), so these rules are plain
            // data: Manual Refresh. If the registry ever lists them, they become Assigned-To and this value must change to 0.
            RuleSyncMode: SyncModeManualRefresh,
            Rules: new[]
            {
                // Report Card matches Matter's names for attorney/paralegal/
                // external/internal but renames law-firm 1 specifically
                // (sprk_assignedlawfirm1 -> sprk_assignedtolawfirm1); law-firm 2
                // keeps the same name. Verified via MCP describe('tables/sprk_reportcard').
                new FieldMappingRuleSeedItem("sprk_assignedattorney1", "sprk_assignedattorney1", 1),
                new FieldMappingRuleSeedItem("sprk_assignedattorney2", "sprk_assignedattorney2", 2),
                new FieldMappingRuleSeedItem("sprk_assignedparalegal1", "sprk_assignedparalegal1", 3),
                new FieldMappingRuleSeedItem("sprk_assignedparalegal2", "sprk_assignedparalegal2", 4),
                new FieldMappingRuleSeedItem("sprk_assignedlawfirm1", "sprk_assignedtolawfirm1", 5),
                new FieldMappingRuleSeedItem("sprk_assignedlawfirm2", "sprk_assignedlawfirm2", 6),
                new FieldMappingRuleSeedItem("sprk_assignedtoexternal", "sprk_assignedtoexternal", 7),
                new FieldMappingRuleSeedItem("sprk_assignedtointernal", "sprk_assignedtointernal", 8),
            }),
        // ISS-071 (#3755): the three attorney-matrix profiles dev holds active and a stamp lacked. Each is a literal copy of dev's
        // 8 rules (re-read 2026-12-05): the same column names on both sides, Lookup to Lookup, Copy. Every target is an
        // Assigned-To column of its table in the access registry (sprk_project, sprk_matter, sprk_workassignment), so the rules
        // are One-time, as Set-FieldMappingRuleSyncMode classes them and as dev holds them.
        new FieldMappingProfileSeedItem(
            ProfileName: "Matter to Project (Attorney Matrix)",
            SourceEntityLogicalName: MatterLogicalName,
            TargetEntityLogicalName: "sprk_project",
            RuleSyncMode: SyncModeOneTime,
            Rules: AttorneyMatrixSameNameRules),
        new FieldMappingProfileSeedItem(
            ProfileName: "Project to Matter (Attorney Matrix)",
            SourceEntityLogicalName: "sprk_project",
            TargetEntityLogicalName: MatterLogicalName,
            RuleSyncMode: SyncModeOneTime,
            Rules: AttorneyMatrixSameNameRules),
        new FieldMappingProfileSeedItem(
            ProfileName: "Matter to Work Assignment (Attorney Matrix)",
            SourceEntityLogicalName: MatterLogicalName,
            TargetEntityLogicalName: "sprk_workassignment",
            RuleSyncMode: SyncModeOneTime,
            Rules: AttorneyMatrixSameNameRules),
    };

    private readonly HttpClient _httpClient;
    private readonly AppConfigSeedOptions _options;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly ILogger<DataverseWebApiFieldMappingSeeder> _logger;

    /// <inheritdoc/>
    public string ScopeName => AppConfigSeedScopes.FieldMapping;

    /// <summary>Constructs the seeder bound to a typed <see cref="HttpClient"/> (production).</summary>
    public DataverseWebApiFieldMappingSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiFieldMappingSeeder> logger)
        : this(httpClient, options, logger,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>
    /// Test seam constructor — injects a <paramref name="credentialFactory"/>
    /// so tests never invoke the real DefaultAzureCredential chain.
    /// </summary>
    internal DataverseWebApiFieldMappingSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiFieldMappingSeeder> logger,
        Func<string, TokenCredential> credentialFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
        _credentialFactory = credentialFactory;
        _httpClient.Timeout = _options.DataverseRequestTimeout;
    }

    /// <inheritdoc/>
    public async Task<AppConfigSeederResult> SeedAsync(
        AppConfigSeedInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetDataverseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TenantId);

        // FR-39: the rows are owned by H7c's team and are never written without it (fail closed, before any read or write).
        if (string.IsNullOrWhiteSpace(input.CustomerConfigurationOwnerTeamId)
            || !Guid.TryParse(input.CustomerConfigurationOwnerTeamId, out var teamId) || teamId == Guid.Empty)
        {
            return AppConfigSeederResult.Failed(
                "field-mapping seed FAILED — InterStepState.CustomerConfigurationOwnerTeamId is " +
                (string.IsNullOrWhiteSpace(input.CustomerConfigurationOwnerTeamId)
                    ? "missing"
                    : $"not a GUID ('{input.CustomerConfigurationOwnerTeamId}')") +
                ". H7c (customer owner teams) writes it before H12b; the field-mapping rows are owned by that team (FR-39) and are " +
                "never written without it. Nothing was read or written.");
        }

        if (!Uri.TryCreate(input.TargetDataverseUrl, UriKind.Absolute, out var envUri))
        {
            return AppConfigSeederResult.Failed(
                $"field-mapping seed FAILED — target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI.");
        }

        AccessToken token;
        try
        {
            var scope = $"{new Uri(envUri, "/")}".TrimEnd('/') + "/.default";
            var credential = _credentialFactory(input.TenantId);
            token = await credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "H12b field-mapping seeder token acquisition failed for env={EnvUrl}", input.TargetDataverseUrl);
            return AppConfigSeederResult.Failed(
                $"field-mapping seed FAILED — token acquisition error: {ex.GetType().Name}: {ex.Message}");
        }

        var recordTypeCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var processed = new List<string>(SeedProfiles.Count);
        var run = new SeedRun();

        foreach (var profile in SeedProfiles)
        {
            var (failure, outcome) = await UpsertProfileAsync(
                envUri, token.Token, profile, teamId, run, recordTypeCache, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                var diagnostic =
                    $"field-mapping seed FAILED for profile '{profile.ProfileName}': {failure.Diagnostic} " +
                    (processed.Count > 0
                        ? $"({processed.Count} profile(s) already processed this invocation: {string.Join(", ", processed)}.) "
                        : string.Empty) +
                    (run.ReadBackFailed
                        ? string.Empty
                        : "Every upsert is find-by-name (a profile also by its source and target) -> create-if-missing, else re-own a row found by name if another principal owns it (no other column is written), so a full retry is safe.");
                return AppConfigSeederResult.Failed(diagnostic, failure.Evidence);
            }
            processed.Add($"{profile.ProfileName} ({outcome})");
        }

        var okDiagnostic = $"field-mapping seed OK — {processed.Count} profile(s) processed: {string.Join("; ", processed)}. " +
            $"Rows created by this run are owned by the {OwnerTeamLabel} {teamId:D} (read back).";
        if (run.Reowned.Count > 0)
        {
            okDiagnostic += $" {run.Reowned.Count} existing row(s) owned by someone other than the {OwnerTeamLabel} were re-owned to it " +
                $"(read back; no other column written): {string.Join("; ", run.Reowned)}.";
        }

        return AppConfigSeederResult.Ok(okDiagnostic, BuildEvidence(processed, run.Reowned));
    }

    /// <summary>
    /// Resolves both recordtype_ref GUIDs (the profile's source and its
    /// target entity), then finds-or-creates the profile, then finds-or-creates
    /// each of its rules; a pair that already has a profile under another name is
    /// left alone, rules included. Returns (null, "created N rule(s)"|"skipped (exists);
    /// M rule(s) processed") on success or (Failed, "") on a classified failure.
    /// </summary>
    private async Task<(AppConfigSeederResult? Failure, string Outcome)> UpsertProfileAsync(
        Uri envUri,
        string bearerToken,
        FieldMappingProfileSeedItem profile,
        Guid teamId,
        SeedRun run,
        Dictionary<string, string> recordTypeCache,
        CancellationToken cancellationToken)
    {
        var sourceIdResult = await ResolveRecordTypeRefIdAsync(
            envUri, bearerToken, profile.SourceEntityLogicalName, recordTypeCache, cancellationToken).ConfigureAwait(false);
        if (sourceIdResult.Failure is not null)
        {
            return (sourceIdResult.Failure, string.Empty);
        }

        var targetIdResult = await ResolveRecordTypeRefIdAsync(
            envUri, bearerToken, profile.TargetEntityLogicalName, recordTypeCache, cancellationToken).ConfigureAwait(false);
        if (targetIdResult.Failure is not null)
        {
            return (targetIdResult.Failure, string.Empty);
        }

        var profileIdResult = await FindOrCreateProfileAsync(
            envUri, bearerToken, profile.ProfileName, sourceIdResult.Id!, targetIdResult.Id!, teamId, run, cancellationToken)
            .ConfigureAwait(false);
        if (profileIdResult.Failure is not null)
        {
            return (profileIdResult.Failure, string.Empty);
        }

        if (profileIdResult.Id is null)
        {
            return (null, profileIdResult.Outcome);
        }

        var ruleOutcomes = new List<string>(profile.Rules.Count);
        foreach (var rule in profile.Rules)
        {
            var (ruleFailure, ruleOutcome) = await FindOrCreateRuleAsync(
                envUri, bearerToken, profileIdResult.Id!, profile.ProfileName, profile.RuleSyncMode, rule, teamId, run, cancellationToken)
                .ConfigureAwait(false);
            if (ruleFailure is not null)
            {
                return (AppConfigSeederResult.Failed(
                    $"rule '{rule.SourceField} -> {rule.TargetField}' FAILED: {ruleFailure.Diagnostic} " +
                    (ruleOutcomes.Count > 0
                        ? $"({ruleOutcomes.Count} rule(s) already processed for this profile: {string.Join(", ", ruleOutcomes)}.)"
                        : string.Empty),
                    ruleFailure.Evidence), string.Empty);
            }
            ruleOutcomes.Add($"{rule.SourceField}->{rule.TargetField} ({ruleOutcome})");
        }

        return (null, $"{profileIdResult.Outcome}; {ruleOutcomes.Count} rule(s): {string.Join(", ", ruleOutcomes)}");
    }

    /// <summary>
    /// Resolves a <c>sprk_recordtype_ref</c> row's GUID by logical name,
    /// caching the result for the lifetime of one <see cref="SeedAsync"/>
    /// invocation (Matter is the source of five profiles and the target of
    /// one). Fails loud (never silently invents/skips) when the row is
    /// missing — see file header FK PRE-REQUISITE note.
    /// </summary>
    private async Task<(string? Id, AppConfigSeederResult? Failure)> ResolveRecordTypeRefIdAsync(
        Uri envUri, string bearerToken, string logicalName, Dictionary<string, string> cache, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(logicalName, out var cachedId))
        {
            return (cachedId, null);
        }

        // The order is the BFF's own (DataverseWebApiService.LookupRecordTypeIdsAsync): a profile bound to another row of a table
        // listed twice would never apply (#4682).
        var filter = $"sprk_recordlogicalname eq '{logicalName.Replace("'", "''", StringComparison.Ordinal)}'";
        var getUri = new Uri(envUri,
            $"/api/data/v9.2/sprk_recordtype_refs?$filter={Uri.EscapeDataString(filter)}" +
            "&$select=sprk_recordtype_refid,sprk_recordlogicalname&$orderby=statecode%20asc,sprk_recordtype_refid%20asc");

        JsonDocument getDoc;
        try
        {
            using var getRequest = BuildRequest(HttpMethod.Get, getUri, bearerToken);
            using var getResponse = await _httpClient.SendAsync(getRequest, cancellationToken).ConfigureAwait(false);
            if (!getResponse.IsSuccessStatusCode)
            {
                var body = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return (null, AppConfigSeederResult.Failed(
                    $"recordtype_ref lookup GET for '{logicalName}' returned {(int)getResponse.StatusCode} " +
                    $"{getResponse.StatusCode}. Body: {Truncate(body, 400)}"));
            }
            var text = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            getDoc = JsonDocument.Parse(text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (null, AppConfigSeederResult.Failed(
                $"recordtype_ref lookup GET for '{logicalName}' infrastructure error: {ex.GetType().Name}: {ex.Message}"));
        }

        using (getDoc)
        {
            var values = getDoc.RootElement.GetProperty("value");
            if (values.GetArrayLength() == 0)
            {
                return (null, AppConfigSeederResult.Failed(
                    $"no sprk_recordtype_ref row exists for logical name '{logicalName}'. Per " +
                    "docs/guides/FIELD-MAPPING-ADMIN-GUIDE.md Troubleshooting, a target/source entity must have a " +
                    "sprk_recordtype_ref row before a field-mapping profile can reference it — a developer must add " +
                    "the missing registry row (this happened for Report Card during the framework's initial live " +
                    "seeding and is a known onboarding step, not an error in this seeder)."));
            }
            var id = values[0].GetProperty("sprk_recordtype_refid").GetString()!;
            cache[logicalName] = id;
            return (id, null);
        }
    }

    /// <summary>
    /// Finds an existing profile by <c>sprk_name</c>; if absent, and the pair has
    /// no active profile under another name (then the id is null and the outcome
    /// names it), POSTs a new one bound to the resolved source/target recordtype_ref rows. Skip-if-
    /// found (parity with the sibling WorkspaceLayout seeder's default
    /// no-refresh behavior — see file header).
    /// </summary>
    private async Task<(string? Id, string Outcome, AppConfigSeederResult? Failure)> FindOrCreateProfileAsync(
        Uri envUri, string bearerToken, string profileName, string sourceRecordTypeId, string targetRecordTypeId,
        Guid teamId, SeedRun run, CancellationToken cancellationToken)
    {
        var escapedName = profileName.Replace("'", "''", StringComparison.Ordinal);
        var getUri = new Uri(envUri,
            $"/api/data/v9.2/sprk_fieldmappingprofiles?$filter={Uri.EscapeDataString($"sprk_name eq '{escapedName}'")}" +
            "&$select=sprk_fieldmappingprofileid,sprk_name,_ownerid_value");

        JsonDocument getDoc;
        try
        {
            using var getRequest = BuildRequest(HttpMethod.Get, getUri, bearerToken);
            using var getResponse = await _httpClient.SendAsync(getRequest, cancellationToken).ConfigureAwait(false);
            if (!getResponse.IsSuccessStatusCode)
            {
                var body = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return (null, string.Empty, AppConfigSeederResult.Failed(
                    $"profile lookup GET returned {(int)getResponse.StatusCode} {getResponse.StatusCode}. " +
                    $"Body: {Truncate(body, 400)}"));
            }
            var text = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            getDoc = JsonDocument.Parse(text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (null, string.Empty, AppConfigSeederResult.Failed(
                $"profile lookup GET infrastructure error: {ex.GetType().Name}: {ex.Message}"));
        }

        string? existingProfileId = null;
        var foreignProfiles = new List<ForeignRow>();
        using (getDoc)
        {
            var values = getDoc.RootElement.GetProperty("value");
            if (values.GetArrayLength() > 0)
            {
                existingProfileId = values[0].GetProperty("sprk_fieldmappingprofileid").GetString()!;
            }

            if (ForeignRows(values, "sprk_fieldmappingprofileid", teamId, id => $"profile '{profileName}' ({id})", foreignProfiles) is { } idProblem)
            {
                return (null, string.Empty, AppConfigSeederResult.Failed(idProblem));
            }
        }

        if (existingProfileId is not null)
        {
            if (await ReownAllAsync(envUri, bearerToken, "sprk_fieldmappingprofiles", "sprk_fieldmappingprofileid", foreignProfiles, teamId, run,
                    cancellationToken).ConfigureAwait(false) is { } reownFailure)
            {
                return (null, string.Empty, reownFailure);
            }

            return (existingProfileId, $"skipped (exists: {existingProfileId})", null);
        }

        var (otherProfile, pairFailure) = await FindOtherProfileOfPairAsync(
            envUri, bearerToken, sourceRecordTypeId, targetRecordTypeId, teamId, cancellationToken).ConfigureAwait(false);
        if (pairFailure is not null || otherProfile is not null)
        {
            return (null, otherProfile ?? string.Empty, pairFailure);
        }

        using var postRequest = BuildRequest(HttpMethod.Post, "sprk_fieldmappingprofiles", envUri, bearerToken);
        postRequest.Content = JsonContent.Create(ProfileCreateBody(profileName, sourceRecordTypeId, targetRecordTypeId, teamId));
        postRequest.Headers.Add("Prefer", "return=representation");

        using var postResponse = await _httpClient.SendAsync(postRequest, cancellationToken).ConfigureAwait(false);
        if (!postResponse.IsSuccessStatusCode)
        {
            var body = await postResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (null, string.Empty, AppConfigSeederResult.Failed(
                $"POST sprk_fieldmappingprofiles returned {(int)postResponse.StatusCode} {postResponse.StatusCode}. " +
                $"Body: {Truncate(body, 400)}"));
        }

        var createdText = await postResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (CreatedId(createdText, "sprk_fieldmappingprofileid") is not { } createdId)
        {
            return (null, string.Empty, AppConfigSeederResult.Failed(
                "POST sprk_fieldmappingprofiles succeeded but returned no sprk_fieldmappingprofileid, so its owner cannot be read back " +
                "and its rules cannot be bound."));
        }

        run.Created.Add(("sprk_fieldmappingprofiles", createdId));
        if (await ReadBackOwnerAsync(envUri, bearerToken, "sprk_fieldmappingprofiles", "sprk_fieldmappingprofileid", createdId, teamId, run, cancellationToken)
                .ConfigureAwait(false) is { } ownerFailure)
        {
            return (null, string.Empty, ownerFailure);
        }

        return (createdId.ToString("D"), $"created {createdId:D}", null);
    }

    /// <summary>
    /// #4683: the active profiles the pair already has under another name, as the outcome that names them (the first is the one
    /// the BFF applies), or null when there is none. A lookup that fails or cannot be read is a failure, never "none".
    /// </summary>
    /// <remarks>Filter and order are the BFF's own (DataverseWebApiService, FieldMappingColumns.ProfileOrder). A profile with a
    /// Purpose Key does not count: the BFF's pair reads take blank keys only (<c>sprk_purposekey eq null</c>), so that pair still needs its
    /// general profile. The column is in SpaarkeMaster since 1.3.7.0.</remarks>
    private async Task<(string? Outcome, AppConfigSeederResult? Failure)> FindOtherProfileOfPairAsync(
        Uri envUri, string bearerToken, string sourceRecordTypeId, string targetRecordTypeId, Guid teamId, CancellationToken cancellationToken)
    {
        var filter = $"_sprk_sourcerecordtype_value eq {sourceRecordTypeId} and _sprk_targetrecordtype_value eq {targetRecordTypeId} and statecode eq 0 and sprk_purposekey eq null";
        var getUri = new Uri(envUri,
            $"/api/data/v9.2/sprk_fieldmappingprofiles?$filter={Uri.EscapeDataString(filter)}" +
            "&$select=sprk_fieldmappingprofileid,_ownerid_value&$orderby=createdon%20asc,sprk_fieldmappingprofileid%20asc");
        try
        {
            using var getRequest = BuildRequest(HttpMethod.Get, getUri, bearerToken);
            using var getResponse = await _httpClient.SendAsync(getRequest, cancellationToken).ConfigureAwait(false);
            var text = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!getResponse.IsSuccessStatusCode)
            {
                return (null, AppConfigSeederResult.Failed(
                    $"profile lookup by source and target GET returned {(int)getResponse.StatusCode} {getResponse.StatusCode}. " +
                    $"Body: {Truncate(text, 400)}"));
            }

            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
            {
                return (null, AppConfigSeederResult.Failed(
                    $"profile lookup by source and target GET returned a body without rows. Body: {Truncate(text, 400)}"));
            }

            var found = values.EnumerateArray().Select(row => DescribeOtherProfile(row, teamId)).ToList();
            return found.Count == 0 ? (null, null) : ($"skipped (the pair has another profile: {string.Join(", ", found)})", null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return (null, AppConfigSeederResult.Failed(
                $"profile lookup by source and target GET infrastructure error: {ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>The profile's id, and its owner when that is not the team.</summary>
    private static string DescribeOtherProfile(JsonElement row, Guid teamId)
    {
        var id = row.TryGetProperty("sprk_fieldmappingprofileid", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "(unreadable id)";
        var owner = OwnerOf(row);
        return Guid.TryParse(owner, out var ownerId) && ownerId == teamId
            ? id!
            : $"{id}, owned by '{owner ?? "(unreadable)"}', not by the {OwnerTeamLabel}";
    }

    /// <summary>
    /// Finds an existing rule by (profile, source field, target field); if
    /// absent, POSTs a new Copy rule bound to the profile. Skip-if-found
    /// (same rationale as the profile-level upsert).
    /// </summary>
    private async Task<(AppConfigSeederResult? Failure, string Outcome)> FindOrCreateRuleAsync(
        Uri envUri, string bearerToken, string profileId, string profileName, int ruleSyncMode,
        FieldMappingRuleSeedItem rule, Guid teamId, SeedRun run, CancellationToken cancellationToken)
    {
        // A lookup filters on its _<name>_value form; the bare lookup name is a Dataverse 400 (#1318, FR-05c).
        var filter =
            $"_sprk_fieldmappingprofile_value eq {profileId} and " +
            $"sprk_sourcefield eq '{rule.SourceField.Replace("'", "''", StringComparison.Ordinal)}' and " +
            $"sprk_targetfield eq '{rule.TargetField.Replace("'", "''", StringComparison.Ordinal)}'";
        var getUri = new Uri(envUri,
            $"/api/data/v9.2/sprk_fieldmappingrules?$filter={Uri.EscapeDataString(filter)}" +
            "&$select=sprk_fieldmappingruleid,_ownerid_value");

        JsonDocument getDoc;
        try
        {
            using var getRequest = BuildRequest(HttpMethod.Get, getUri, bearerToken);
            using var getResponse = await _httpClient.SendAsync(getRequest, cancellationToken).ConfigureAwait(false);
            if (!getResponse.IsSuccessStatusCode)
            {
                var body = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return (AppConfigSeederResult.Failed(
                    $"rule lookup GET returned {(int)getResponse.StatusCode} {getResponse.StatusCode}. " +
                    $"Body: {Truncate(body, 400)}"), string.Empty);
            }
            var text = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            getDoc = JsonDocument.Parse(text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (AppConfigSeederResult.Failed(
                $"rule lookup GET infrastructure error: {ex.GetType().Name}: {ex.Message}"), string.Empty);
        }

        string? existingRuleId = null;
        var foreignRules = new List<ForeignRow>();
        using (getDoc)
        {
            var values = getDoc.RootElement.GetProperty("value");
            if (values.GetArrayLength() > 0)
            {
                existingRuleId = values[0].GetProperty("sprk_fieldmappingruleid").GetString()!;
            }

            if (ForeignRows(values, "sprk_fieldmappingruleid", teamId,
                    id => $"rule '{rule.SourceField} -> {rule.TargetField}' of '{profileName}' ({id})", foreignRules) is { } idProblem)
            {
                return (AppConfigSeederResult.Failed(idProblem), string.Empty);
            }
        }

        if (existingRuleId is not null)
        {
            if (await ReownAllAsync(envUri, bearerToken, "sprk_fieldmappingrules", "sprk_fieldmappingruleid", foreignRules, teamId, run,
                    cancellationToken).ConfigureAwait(false) is { } reownFailure)
            {
                return (reownFailure, string.Empty);
            }

            return (null, $"skipped (exists: {existingRuleId})");
        }

        using var postRequest = BuildRequest(HttpMethod.Post, "sprk_fieldmappingrules", envUri, bearerToken);
        postRequest.Content = JsonContent.Create(RuleCreateBody(profileId, profileName, ruleSyncMode, rule, teamId));
        postRequest.Headers.Add("Prefer", "return=representation");

        using var postResponse = await _httpClient.SendAsync(postRequest, cancellationToken).ConfigureAwait(false);
        if (!postResponse.IsSuccessStatusCode)
        {
            var body = await postResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (AppConfigSeederResult.Failed(
                $"POST sprk_fieldmappingrules returned {(int)postResponse.StatusCode} {postResponse.StatusCode}. " +
                $"Body: {Truncate(body, 400)}"), string.Empty);
        }

        var createdText = await postResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (CreatedId(createdText, "sprk_fieldmappingruleid") is not { } createdId)
        {
            return (AppConfigSeederResult.Failed(
                "POST sprk_fieldmappingrules succeeded but returned no sprk_fieldmappingruleid, so its owner cannot be read back."), string.Empty);
        }

        run.Created.Add(("sprk_fieldmappingrules", createdId));
        if (await ReadBackOwnerAsync(envUri, bearerToken, "sprk_fieldmappingrules", "sprk_fieldmappingruleid", createdId, teamId, run, cancellationToken)
                .ConfigureAwait(false) is { } ownerFailure)
        {
            return (ownerFailure, string.Empty);
        }

        return (null, $"created {createdId:D}");
    }

    /// <summary>A new profile, owned on the create by the Customer Configuration Owners team (FR-39).</summary>
    private static Dictionary<string, object?> ProfileCreateBody(
        string profileName, string sourceRecordTypeId, string targetRecordTypeId, Guid teamId) => new(StringComparer.Ordinal)
        {
            ["sprk_name"] = profileName,
            [SourceRecordTypeBind] = $"/sprk_recordtype_refs({sourceRecordTypeId})",
            [TargetRecordTypeBind] = $"/sprk_recordtype_refs({targetRecordTypeId})",
            ["ownerid@odata.bind"] = $"/teams({teamId:D})",
        };

    /// <summary>A new Copy rule bound to its profile, owned on the create by the Customer Configuration Owners team (FR-39).</summary>
    private static Dictionary<string, object?> RuleCreateBody(
        string profileId, string profileName, int ruleSyncMode, FieldMappingRuleSeedItem rule, Guid teamId) => new(StringComparer.Ordinal)
        {
            ["sprk_name"] = $"{rule.SourceField} -> {rule.TargetField} ({profileName})",
            ["sprk_FieldMappingProfile@odata.bind"] = $"/sprk_fieldmappingprofiles({profileId})",
            ["sprk_mapping_type"] = 0, // Copy — per FIELD-MAPPING-ADMIN-GUIDE.md Configuration Enum Reference
            ["sprk_sourcefield"] = rule.SourceField,
            ["sprk_targetfield"] = rule.TargetField,
            ["sprk_sourcefieldtype"] = 1, // Lookup
                                          // T186 L57: the target type is a different option set from the source type — Lookup is 100000001
                                          // (live spaarkedev1 rules and ACME metadata); 1 is not a valid option and Dataverse refuses it.
            ["sprk_targetfieldtype"] = TargetFieldTypeLookup,
            ["sprk_executionorder"] = rule.ExecutionOrder,
            ["sprk_syncmode"] = ruleSyncMode,
            ["sprk_isactive"] = true,
            ["ownerid@odata.bind"] = $"/teams({teamId:D})",
        };

    /// <summary>
    /// FR-39 read-back: a row this run created must be owned by the team. Anything else (another owner, an unreadable owner, a
    /// missing row, a GET that fails or throws) fails the scope; the seeder never retries under another owner. Before failing,
    /// every row this run created is deleted, so the failure survives a resume (see <see cref="RemoveCreatedRowsAsync"/>).
    /// </summary>
    private async Task<AppConfigSeederResult?> ReadBackOwnerAsync(
        Uri envUri, string bearerToken, string entitySet, string idColumn, Guid id, Guid teamId, SeedRun run, CancellationToken cancellationToken)
    {
        var (problem, ownerMismatch) = await CheckOwnerAsync(envUri, bearerToken, entitySet, idColumn, id, teamId, "this run created", cancellationToken)
            .ConfigureAwait(false);
        if (problem is null)
        {
            return null;
        }

        // A row this run created that is not verified is never left for a resume to find as an existing row.
        run.ReadBackFailed = true;
        var (removed, left) = await RemoveCreatedRowsAsync(envUri, bearerToken, run, cancellationToken).ConfigureAwait(false);
        if (left.Count == 0)
        {
            return AppConfigSeederResult.Failed(
                problem + $" The {removed.Count} row(s) this run created were deleted ({string.Join(", ", removed)}), so a resume re-creates " +
                "them under the team." +
                (ownerMismatch
                    ? " The seeder does not retry under another owner: check that the team holds the Customer Configuration Owner role (H7c) and resume."
                    : string.Empty));
        }

        return AppConfigSeederResult.Failed(
            problem + $" {left.Count} row(s) this run created could not be removed: {string.Join("; ", left)}. A resume would find them as " +
            $"existing rows and keep them unverified, so an operator must delete them or re-own them to the {OwnerTeamLabel} {teamId:D} " +
            "before resuming." + (removed.Count > 0 ? $" Removed: {string.Join(", ", removed)}." : string.Empty));
    }

    /// <summary>
    /// Reads one row's owner by id. Returns (null, false) when the team owns it; otherwise the problem (an error status, an absent row,
    /// a GET that throws) and whether it was an owner mismatch. <paramref name="whose"/> names the row in the problem text.
    /// </summary>
    private async Task<(string? Problem, bool OwnerMismatch)> CheckOwnerAsync(
        Uri envUri, string bearerToken, string entitySet, string idColumn, Guid id, Guid teamId, string whose, CancellationToken cancellationToken)
    {
        var getUri = new Uri(envUri,
            $"{Api}{entitySet}?$filter={Uri.EscapeDataString($"{idColumn} eq {id:D}")}&$select={idColumn},_ownerid_value");
        try
        {
            using var getRequest = BuildRequest(HttpMethod.Get, getUri, bearerToken);
            using var getResponse = await _httpClient.SendAsync(getRequest, cancellationToken).ConfigureAwait(false);
            var text = await getResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!getResponse.IsSuccessStatusCode)
            {
                return ($"owner read-back GET {entitySet} {id:D} returned {(int)getResponse.StatusCode} {getResponse.StatusCode}. Body: {Truncate(text, 400)}", false);
            }

            using var doc = JsonDocument.Parse(text);
            var values = doc.RootElement.GetProperty("value");
            if (values.GetArrayLength() == 0)
            {
                return ($"owner read-back: the {entitySet} row {id:D} {whose} is absent.", false);
            }

            var owner = OwnerOf(values[0]);
            return Guid.TryParse(owner, out var ownerId) && ownerId == teamId
                ? (null, false)
                : ($"the {entitySet} row {id:D} {whose} is owned by '{owner ?? "(unreadable)"}', not the {OwnerTeamLabel} {teamId:D} (FR-39).", true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return ($"owner read-back GET {entitySet} {id:D} infrastructure error: {ex.GetType().Name}: {ex.Message}", false);
        }
    }

    /// <summary>
    /// Re-owns each existing row the lookup matched whose owner is not the team (design §13.3a; owner decision 2026-12-01): a
    /// conditional PATCH (<c>If-Match: *</c>, so a row deleted since the lookup is never re-created) whose body is the owner bind
    /// alone (<see cref="ReownBody"/>), then the owner read back. The first failure fails the scope; nothing is deleted (an existing
    /// row is not this run's) and a resume re-owns it again. Each re-owned row is named in <see cref="SeedRun.Reowned"/>.
    /// </summary>
    private async Task<AppConfigSeederResult?> ReownAllAsync(
        Uri envUri, string bearerToken, string entitySet, string idColumn, IReadOnlyList<ForeignRow> rows, Guid teamId, SeedRun run,
        CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            string? problem;
            try
            {
                using var patchRequest = BuildRequest(HttpMethod.Patch, new Uri(envUri, $"{Api}{entitySet}({row.Id:D})"), bearerToken);
                patchRequest.Headers.Add("If-Match", "*");
                patchRequest.Content = JsonContent.Create(ReownBody(teamId));
                using var patchResponse = await _httpClient.SendAsync(patchRequest, cancellationToken).ConfigureAwait(false);
                if (patchResponse.IsSuccessStatusCode)
                {
                    (problem, _) = await CheckOwnerAsync(envUri, bearerToken, entitySet, idColumn, row.Id, teamId, "just re-owned", cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    var body = await patchResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    problem = $"re-own PATCH {entitySet} {row.Id:D} returned {(int)patchResponse.StatusCode} {patchResponse.StatusCode}. Body: {Truncate(body, 400)}";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                problem = $"re-own PATCH {entitySet} {row.Id:D} infrastructure error: {ex.GetType().Name}: {ex.Message}";
            }

            if (problem is not null)
            {
                return AppConfigSeederResult.Failed(
                    $"re-owning the existing {row.What} (owned by '{row.Owner ?? "(unreadable)"}') to the {OwnerTeamLabel} {teamId:D} failed: " +
                    problem + " No other column of the row was written. Check that the team holds the Customer Configuration Owner role (H7c). " +
                    (run.Reowned.Count > 0 ? $"Re-owned before the failure: {string.Join("; ", run.Reowned)}. " : string.Empty));
            }

            run.Reowned.Add($"{row.What}, was '{row.Owner ?? "(unreadable)"}'");
        }

        return null;
    }

    /// <summary>The re-own body of an existing configuration row: the owner bind to the Customer Configuration Owners team, and nothing
    /// else, so no other column of an existing row is ever written (FR-39, design §13.3a).</summary>
    private static Dictionary<string, object?> ReownBody(Guid teamId) => new(StringComparer.Ordinal)
    {
        ["ownerid@odata.bind"] = $"/teams({teamId:D})",
    };

    /// <summary>
    /// Deletes every row this run created, newest first (a profile's rules before the profile they are bound to). A row already gone
    /// (404) counts as removed. Returns the rows removed and, for each row that could not be removed, its table, id and reason.
    /// </summary>
    private async Task<(List<string> Removed, List<string> Left)> RemoveCreatedRowsAsync(
        Uri envUri, string bearerToken, SeedRun run, CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        var left = new List<string>();
        for (var i = run.Created.Count - 1; i >= 0; i--)
        {
            var (entitySet, id) = run.Created[i];
            try
            {
                using var deleteRequest = BuildRequest(HttpMethod.Delete, new Uri(envUri, $"{Api}{entitySet}({id:D})"), bearerToken);
                using var deleteResponse = await _httpClient.SendAsync(deleteRequest, cancellationToken).ConfigureAwait(false);
                if (deleteResponse.IsSuccessStatusCode || deleteResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    removed.Add($"{entitySet} {id:D}");
                    run.Created.RemoveAt(i);
                }
                else
                {
                    left.Add($"{entitySet} {id:D} (DELETE returned {(int)deleteResponse.StatusCode} {deleteResponse.StatusCode})");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                left.Add($"{entitySet} {id:D} (DELETE infrastructure error: {ex.GetType().Name}: {ex.Message})");
            }
        }

        if (left.Count > 0)
        {
            _logger.LogWarning("H12b field-mapping seeder could not remove {Count} unverified row(s) it created: {Rows}", left.Count, string.Join("; ", left));
        }

        return (removed, left);
    }

    /// <summary>An existing row the lookup matched whose owner is not the team: its id, its current owner text and how it is named.</summary>
    private sealed record ForeignRow(Guid Id, string? Owner, string What);

    /// <summary>
    /// Adds to <paramref name="rows"/> every row of a lookup's <paramref name="values"/> owned by anyone other than the team (every
    /// match, not only the first). Returns a problem when such a row has no readable id (it could not be re-owned), else null.
    /// </summary>
    private static string? ForeignRows(JsonElement values, string idColumn, Guid teamId, Func<string, string> describe, List<ForeignRow> rows)
    {
        foreach (var row in values.EnumerateArray())
        {
            var owner = OwnerOf(row);
            if (Guid.TryParse(owner, out var ownerId) && ownerId == teamId)
            {
                continue;
            }

            var idText = row.TryGetProperty(idColumn, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (!Guid.TryParse(idText, out var id) || id == Guid.Empty)
            {
                return $"an existing row matched by the lookup ({idColumn} '{idText ?? "(unreadable)"}') is owned by '{owner ?? "(unreadable)"}' " +
                    "and has no readable id, so it cannot be re-owned.";
            }

            rows.Add(new ForeignRow(id, owner, describe(id.ToString("D"))));
        }

        return null;
    }

    private static string? OwnerOf(JsonElement row)
        => row.TryGetProperty("_ownerid_value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The id of a created row from its return=representation body; null when absent or not a GUID.</summary>
    private static Guid? CreatedId(string createdText, string idColumn)
    {
        try
        {
            using var createdDoc = JsonDocument.Parse(createdText);
            return createdDoc.RootElement.TryGetProperty(idColumn, out var idEl)
                   && idEl.ValueKind == JsonValueKind.String && Guid.TryParse(idEl.GetString(), out var id) && id != Guid.Empty
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement BuildEvidence(IReadOnlyList<string> processed, IReadOnlyList<string> reowned)
    {
        var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { profiles = processed, reowned }));
        return doc.RootElement.Clone();
    }

    /// <summary>A request to an entity set of the environment (the create shape: method, then the literal entity set).</summary>
    private static HttpRequestMessage BuildRequest(HttpMethod method, string entitySet, Uri envUri, string bearerToken)
        => BuildRequest(method, new Uri(envUri, Api + entitySet), bearerToken);

    private static HttpRequestMessage BuildRequest(HttpMethod method, Uri uri, string bearerToken)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("OData-Version", ODataVersion);
        request.Headers.Add("OData-MaxVersion", ODataVersion);
        return request;
    }

    private static string Truncate(string s, int max)
        => string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...[truncated]";

    /// <summary>One <see cref="SeedAsync"/> run: the rows it created (in creation order) and the existing rows it re-owned to the
    /// team.</summary>
    private sealed class SeedRun
    {
        public List<string> Reowned { get; } = new();

        public List<(string EntitySet, Guid Id)> Created { get; } = new();

        /// <summary>
        /// A read-back did not verify a row this run created, so the run's rows were deleted or named as left: the failure says what
        /// a resume does, and no "retry is safe" text is added.
        /// </summary>
        public bool ReadBackFailed { get; set; }
    }

    /// <summary>One default field-mapping profile this seeder maintains. Exposed <c>internal</c> so tests can construct fixtures directly.</summary>
    /// <param name="RuleSyncMode">The <c>sprk_syncmode</c> every rule of the profile is created with: the value of the rules'
    /// class (see <see cref="SyncModeOneTime"/>; task 040).</param>
    /// <param name="SourceEntityLogicalName">The table the profile maps from (<c>sprk_SourceRecordType</c>), resolved to its
    /// <c>sprk_recordtype_ref</c> row by logical name (ISS-071: Project→Matter's source is <c>sprk_project</c>).</param>
    internal sealed record FieldMappingProfileSeedItem(
        string ProfileName,
        string SourceEntityLogicalName,
        string TargetEntityLogicalName,
        int RuleSyncMode,
        IReadOnlyList<FieldMappingRuleSeedItem> Rules);

    /// <summary>One Copy rule within a profile. Exposed <c>internal</c> so tests can construct fixtures directly.</summary>
    internal sealed record FieldMappingRuleSeedItem(string SourceField, string TargetField, int ExecutionOrder);
}
