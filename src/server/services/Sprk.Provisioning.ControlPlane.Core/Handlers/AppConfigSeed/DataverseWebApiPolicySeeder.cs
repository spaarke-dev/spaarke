// -----------------------------------------------------------------------------
// DataverseWebApiPolicySeeder.cs
//
// #2300: H12b scope "policies". Creates the ontology policies (sprk_policy + sprk_policyversion) on a new customer
// environment, so the stamp's nightly signal evaluator has rules to run. Until now policies reached an environment only
// through the operator script scripts/Apply-DoLanePolicies.ps1; this is a faithful C# port of that script's APPLY mode
// with -CustomerBusinessUnit (every row this run creates is owned by the customer's restricted-content owner team).
//
// DEFINITIONS (embedded, see PolicyDefinition), in this order: config/do-lane.policies.json,
// config/know-promotion.policies.json, config/intake-approval.policies.json.
//
// ORDER OF WORK
//   1. Lint every definition (PolicyDefinition) -> Failed before anything is read or written.
//   2. The owner team id (InterStepState.RestrictedContentOwnerTeamId, written by H7c, which runs before H12b through
//      H9 <- H7c) must be present and a GUID.
//   3. Option labels -> values from the LIVE picklist metadata (sprk_policy: sprk_lane, sprk_subjecttype, sprk_worktype,
//      sprk_severity; sprk_policyversion: sprk_ruletype). A label the column lacks -> Failed before any write.
//   4. The owner team is re-checked by id: it exists, teamtype 0 (Owner), isdefault false, and has NO member of any kind.
//      Anything else, or an unreadable answer -> Failed before any write.
//   5. Per definition, per policy (the script's order), JUDGE BEFORE WRITE: every row of the policy is read and judged first (rule
//      domain, code, an administrator's change, each version's immutable columns, the ends, the pointer); any refusal -> Failed with
//      nothing of that policy written. Then: policy row (absent -> POST; present -> PATCH what differs), each version row (absent ->
//      POST), end the superseded versions, THEN move sprk_currentversion. Every PATCH carries If-Match: * (never an upsert).
//   6. Read every policy and version back and compare; any difference -> Failed (for a row this run created, also the owner and
//      sprk_enabled = PoliciesEnabledOnCreate).
//
// AN ADMINISTRATOR'S CHANGE WINS (PolicyComparison.AdministratorChangeOf, the rule H13's check uses too): a policy an administrator
// RETIRED, or one whose pointer names an active, open version of it that an administrator PUBLISHED through the product, gets no write at
// all; it is named in the result text. A pointer to an absent, foreign, inactive or ended version is not a publish: it is Failed, never
// re-pointed.
//
// SEMANTICS (kept from the script)
//   - A policy is created with sprk_enabled = PoliciesEnabledOnCreate (true). sprk_enabled is NEVER written on an existing row: an
//     administrator may have turned a policy off, and the seed must not turn it back on.
//     DELIBERATE DIFFERENCE FROM scripts/Apply-DoLanePolicies.ps1, which creates rows DISABLED for dev authoring (the author reviews
//     before enabling). A new stamp gets its policies enabled so the Worklist shows items without a manual step. That default is
//     OWNER DECISION 2026-11-30 ("Yes, on by default"). It is the single constant PoliciesEnabledOnCreate (the tests
//     read the constant, not a literal).
//   - ISS-065: a NEW policy is created DISABLED (sprk_enabled = false) when the stamp cannot evaluate its rule: the subject table, or a column
//     the current version's rule body reads (the subject's `when` / `threshold.field`, each exists/notExists clause's table, its filter columns and
//     its join `path`), is absent from the stamp's attribute metadata (EntityDefinitions(...)/Attributes, read once per table per run; a 404 is
//     "table absent"). The BFF's nightly job faults on such a rule, so it must not run until the solution carries the column; the result text
//     names each one ("POL-X created disabled: sprk_a.sprk_b missing"). Any OTHER metadata read failure is a Failed seed, never a silent disable.
//     ISS-071 (#3755): likewise when a filter of the rule names a row BY ID through a lookup column (POL-COMMIT-BUDGET's two triage
//     categories) and the stamp has no row with that id in the lookup's target table (its ManyToOneRelationships, then the rows; any
//     state). A rule whose ids match nothing would never raise what it was written for.
//     An existing row is not judged and not written (the rule above).
//   - An existing row is never re-owned. A row owned by someone else is named in the result text (not a failure); the owner
//     is checked on read-back only for rows this run created.
//   - A version row is immutable (FR-49): a body, plan, template, headline or proposed action that differs, a policy bind or
//     number that differs, or a deactivated row is Failed ("add a new version entry"), never rewritten. The ONE write to an
//     existing version is sprk_inforceto of a superseded version, stamped with the next version's inForceFrom when empty;
//     any other end, or an end on the current version, is Failed.
//   - The policy fields the seed manages on an existing row are name, short name, lane, subject type, work type, severity,
//     priority and counts-toward-suppression; only the ones that differ are patched.
//   - sprk_policy is shared by the rule domains (sprk_domain; RuleDomains, the port of the BFF's allowlist). An existing row whose
//     domain is not empty or Ontology (Billing, Docketing, an unknown value) is another domain's policy: it is Failed before any
//     write for that policy (no PATCH, no version write, no end, no pointer move), and an administrator resolves the collision.
//
// DELIBERATE DIFFERENCES FROM THE SCRIPT
//   - Only the descriptive fields that DIFFER are patched (the script patches all eight when any differs): the same result,
//     a smaller write.
//   - A policy whose sprk_policycode differs is Failed before its writes. The script patches the other fields, never the
//     code, and then fails its own read-back on the code; the code is the policy's identity, so this stops earlier.
//   - Not ported: -WhatIf and -Verify (read-only reports; the control plane has no dry-run seam, and H13 does not need them),
//     the operator Assign-privilege check (the control plane runs as the BFF-class application user, not an operator), and the
//     resolution of the owner team from a business unit (H7c already did it and recorded the id).
//
// WHY A NEW SEEDER (CLAUDE.md section 11):
//   - Existing: DataverseWebApiFixedGridConfigSeeder / DataverseWebApiReferenceDataSeeder / ...FieldMappingSeeder each own one
//     table family with its own compare/write rules; none writes sprk_policy, sprk_policyversion, picklist-label columns or an
//     owner team.
//   - Extension: the rules here (live labels, owner re-check, immutable versions, end-then-pointer order, read-back) would
//     branch every step of an existing seeder. It reuses their scope seam, options, credential idiom and request helpers.
//   - Cost of doing nothing: a provisioned stamp has no policies, so its nightly evaluator raises no signal and the Console
//     Decide and Do lanes stay empty until an operator runs the script by hand.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>H12b <see cref="IAppConfigSeeder"/> for the ontology policies (#2300).</summary>
public sealed class DataverseWebApiPolicySeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls.</summary>
    public const string HttpClientName = "H12b.DataverseWebApiPolicySeeder";

    /// <summary>
    /// The sprk_enabled value of a policy row this seed CREATES. True: a new stamp's policies run from the first nightly pass, so the
    /// Worklist works without a manual step. This deliberately differs from scripts/Apply-DoLanePolicies.ps1 (dev authoring creates
    /// them disabled); owner decision 2026-11-30: "Yes, on by default". Never applied to an existing row.
    /// </summary>
    public const bool PoliciesEnabledOnCreate = true;

    private const string Api = PolicyLiveRead.Api;
    private const string OwnerTeamLabel = "restricted-content owner team";
    private const int MemberReadLimit = 5;

    // Shared with H13's read-only PolicyConfigurationVerifier, so both read the same columns.
    private const string PolicySelect = PolicyLiveRead.PolicySelect;
    private const string VersionSelect = PolicyLiveRead.VersionSelect;

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<IReadOnlyList<PolicyDefinition>> _definitions;
    private readonly ILogger<DataverseWebApiPolicySeeder> _logger;

    /// <inheritdoc/>
    public string ScopeName => AppConfigSeedScopes.Policies;

    /// <summary>Production constructor (named HttpClient, see AppConfigSeedModule).</summary>
    public DataverseWebApiPolicySeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiPolicySeeder> logger)
        : this(httpClient, options, logger,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }),
              () => PolicyDefinition.Embedded)
    {
    }

    /// <summary>Test seam: injects the credential factory and the definitions.</summary>
    internal DataverseWebApiPolicySeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiPolicySeeder> logger,
        Func<string, TokenCredential> credentialFactory,
        Func<IReadOnlyList<PolicyDefinition>> definitions)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        ArgumentNullException.ThrowIfNull(definitions);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _logger = logger;
        _credentialFactory = credentialFactory;
        _definitions = definitions;
    }

    /// <inheritdoc/>
    public async Task<AppConfigSeederResult> SeedAsync(AppConfigSeedInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetDataverseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TenantId);

        IReadOnlyList<PolicyDefinition> definitions;
        try
        {
            definitions = _definitions();
        }
        catch (InvalidOperationException ex)
        {
            return AppConfigSeederResult.Failed($"policies seed FAILED: {ex.Message} Nothing was read or written.");
        }

        var lint = definitions.SelectMany(d => d.Problems.Select(p => $"config/{d.Source}: {p}")).ToList();
        if (lint.Count > 0)
        {
            return AppConfigSeederResult.Failed(
                $"policies seed FAILED: the definitions failed their lint ({lint.Count} problem(s)): " + string.Join("; ", lint) + ". Nothing was read or written.");
        }

        if (string.IsNullOrWhiteSpace(input.RestrictedContentOwnerTeamId) || !Guid.TryParse(input.RestrictedContentOwnerTeamId, out var teamId) || teamId == Guid.Empty)
        {
            return AppConfigSeederResult.Failed(
                "policies seed FAILED: InterStepState.RestrictedContentOwnerTeamId is " +
                (string.IsNullOrWhiteSpace(input.RestrictedContentOwnerTeamId) ? "missing" : $"not a GUID ('{input.RestrictedContentOwnerTeamId}')") +
                ". H7c (customer owner teams) writes it before H12b; the policies are owned by that team and are never written without it. Nothing was read or written.");
        }

        if (!Uri.TryCreate(input.TargetDataverseUrl, UriKind.Absolute, out var envUri))
        {
            return AppConfigSeederResult.Failed($"policies seed FAILED: target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI.");
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(input.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "H12b policy seeder token acquisition failed for env={EnvUrl}", input.TargetDataverseUrl);
            return AppConfigSeederResult.Failed($"policies seed FAILED: token acquisition error: {ex.GetType().Name}: {ex.Message}");
        }

        var dataverse = new Session(_httpClient, envUri, cancellationToken);
        try
        {
            var maps = await OptionMaps.ReadAsync(dataverse, token).ConfigureAwait(false);
            var labelProblems = maps.Check(definitions);
            if (labelProblems.Count > 0)
            {
                throw new SeedFailure(
                    $"{labelProblems.Count} option label(s) of the definitions are not on the live columns: " + string.Join("; ", labelProblems) +
                    ". Nothing was written: fix the definition or the environment's option sets.");
            }

            await CheckOwnerTeamAsync(dataverse, teamId, token).ConfigureAwait(false);

            var run = new ApplyRun(dataverse, maps, new StampColumns(dataverse), teamId);
            foreach (var definition in definitions)
            {
                await run.ApplyAsync(definition, token).ConfigureAwait(false);
            }

            foreach (var definition in definitions)
            {
                await run.ReadBackAsync(definition, token).ConfigureAwait(false);
            }

            return AppConfigSeederResult.Ok(run.Summary(definitions));
        }
        catch (SeedFailure failure)
        {
            return AppConfigSeederResult.Failed($"policies seed FAILED: {failure.Message}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return AppConfigSeederResult.Failed($"policies seed FAILED: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// The owner team, re-read by id: it exists, is an Owner team (teamtype 0), is not the business unit's default team, and has no member
    /// of any kind (the rule of RestrictedContentOwnerTeam, which H7c verified; re-checked because the rows are owned by it from here on).
    /// </summary>
    private static async Task CheckOwnerTeamAsync(Session dataverse, Guid teamId, string bearerToken)
    {
        var teams = await dataverse.RowsAsync($"teams?$select=teamid,teamtype,isdefault&$filter=teamid eq {teamId:D}", bearerToken).ConfigureAwait(false);
        if (teams.Count == 0)
        {
            throw new SeedFailure($"the {OwnerTeamLabel} {teamId:D} does not exist on this environment. Nothing was written.");
        }

        var team = teams[0];
        if (team.Int("teamtype") != 0)
        {
            throw new SeedFailure($"the {OwnerTeamLabel} {teamId:D} is not an Owner team (teamtype {team.Int("teamtype")?.ToString(CultureInfo.InvariantCulture) ?? "unreadable"}). Nothing was written.");
        }

        if (team.Bool("isdefault") != false)
        {
            throw new SeedFailure($"the {OwnerTeamLabel} {teamId:D} is a business unit's default team or its isdefault could not be read. Nothing was written.");
        }

        var members = await dataverse.RowsAsync($"teammemberships?$select=systemuserid&$filter=teamid eq {teamId:D}&$top={MemberReadLimit}", bearerToken).ConfigureAwait(false);
        if (members.Count > 0)
        {
            throw new SeedFailure($"the {OwnerTeamLabel} {teamId:D} has a member; a restricted-content owner team must have none. Nothing was written.");
        }
    }

    /// <summary>
    /// The policy and version work of one seed run: counts, the rows this run created, the rows owned by someone else and the policies an
    /// administrator changed. Every method takes the caller's token as a parameter; nothing here holds it.
    /// </summary>
    private sealed class ApplyRun(Session dv, OptionMaps maps, StampColumns stampColumns, Guid teamId)
    {
        private readonly HashSet<Guid> _created = [];
        private readonly HashSet<Guid> _createdDisabled = [];
        private readonly List<string> _createdDisabledNotes = [];
        private readonly List<string> _foreignOwned = [];
        private readonly List<string> _administratorChanges = [];
        private Guid? _authoredBy;
        private int _policiesCreated;
        private int _policiesUpdated;
        private int _policiesUnchanged;
        private int _versionsCreated;
        private int _versionsUpdated;
        private int _versionsUnchanged;

        internal string Summary(IReadOnlyList<PolicyDefinition> definitions)
        {
            var text =
                $"policies seed OK: {string.Join(", ", definitions.Select(d => d.Kind))}; " +
                $"policies {_policiesCreated} created, {_policiesUpdated} updated, {_policiesUnchanged} unchanged" +
                (_administratorChanges.Count > 0 ? $", {_administratorChanges.Count} left as an administrator changed them" : string.Empty) + "; " +
                $"versions {_versionsCreated} created, {_versionsUpdated} updated, {_versionsUnchanged} unchanged; " +
                "read-back equals the definitions. " + (PoliciesEnabledOnCreate
                    ? "Created policies are ENABLED (sprk_enabled = Yes); an existing row's sprk_enabled is never written."
                    : "Created policies are DISABLED (sprk_enabled = No): the owner enables each after review; an existing row's sprk_enabled is never written.");
            if (_createdDisabledNotes.Count > 0)
            {
                text += $" {_createdDisabledNotes.Count} created policy(ies) are DISABLED (sprk_enabled = No) because this environment cannot evaluate their rule: " +
                        $"{string.Join("; ", _createdDisabledNotes)}. Enable each once the stamp carries the missing table, column or row; the seed never writes sprk_enabled on an existing row.";
            }

            if (_administratorChanges.Count > 0)
            {
                text += $" An administrator's change through the product wins over the seed, so nothing was written for: {string.Join("; ", _administratorChanges)}.";
            }

            if (_foreignOwned.Count > 0)
            {
                text += $" {_foreignOwned.Count} existing row(s) are owned by someone other than the {OwnerTeamLabel} and were not re-owned: {string.Join(", ", _foreignOwned)}.";
            }

            return text;
        }

        /// <summary>
        /// Per policy: reads and judges EVERY row first (domain, code, the administrator's change, version immutables, ends, pointer), and only
        /// when the policy passes writes it: policy (POST or PATCH of what differs), versions (POST), ends (PATCH), pointer (PATCH), in the
        /// product's publish order. A refusal therefore leaves nothing of that policy half-written.
        /// </summary>
        internal async Task ApplyAsync(PolicyDefinition definition, string bearerToken)
        {
            foreach (var policy in definition.Policies)
            {
                // ---- read and judge: no write until every row of this policy is judged ----
                var row = await ReadPolicyAsync(policy.PolicyId, bearerToken).ConfigureAwait(false);
                var change = PolicyAdministratorChange.None;
                var columnDiffs = new List<PolicyColumnDiff>();
                Guid? pointer = null;
                if (row is not null)
                {
                    if (!RuleDomains.IsOntologyPolicy(row.Element))
                    {
                        throw new SeedFailure($"{PolicyComparison.DomainRefusal(policy, row.Element)} Nothing was written for this policy.");
                    }

                    pointer = LiveGuid(row, "_sprk_currentversion_value");
                    change = await AdministratorChangeAsync(policy, row, bearerToken).ConfigureAwait(false);
                    if (change == PolicyAdministratorChange.Retired)
                    {
                        _administratorChanges.Add(PolicyComparison.AdministratorChangeNote(policy, change, pointer)!);
                        continue;
                    }

                    if (PolicyComparison.JudgesPolicyColumns(change))
                    {
                        columnDiffs = PolicyDiffs(policy, row).Where(d => d.Column != "sprk_currentversion").ToList();
                        if (columnDiffs.Find(d => d.Column == "sprk_policycode") is { } codeDiff)
                        {
                            throw new SeedFailure(
                                $"{policy.Code}: the policy row {policy.PolicyId:D} has {codeDiff.Text}. The code is the policy's identity and is never rewritten. Nothing was written for this policy.");
                        }

                        if (PolicyComparison.PointsOutsideTheDefinition(policy, pointer))
                        {
                            // Not an administrator's publish (AdministratorChangeAsync said None): the version is absent, another policy's, inactive or ended.
                            throw new SeedFailure(
                                $"{policy.Code}: sprk_currentversion names version {pointer:D}, which is not a version of the definition and not an active, " +
                                "open version of this policy. It is never re-pointed over: an administrator must settle it. Nothing was written for this policy.");
                        }
                    }
                }

                var versionRows = new List<(PolicyVersionEntry Version, Row? Row)>();
                foreach (var version in policy.Versions)
                {
                    var versionRow = await ReadVersionAsync(version.VersionId, bearerToken).ConfigureAwait(false);
                    if (versionRow is not null)
                    {
                        // sprk_inforceto is judged below (stamped when it is the allowed write, drift otherwise).
                        var diffs = VersionDiffs(policy, version, versionRow, includeEnd: false);
                        if (diffs.Count > 0)
                        {
                            throw new SeedFailure(
                                $"{policy.Code} v{version.VersionNumber}: the live version differs from the definition ({string.Join(", ", diffs)}). " +
                                "A published version is immutable (FR-49): add a NEW version entry instead of editing this one. Nothing was written for this policy.");
                        }
                    }

                    versionRows.Add((version, versionRow));
                }

                if (change == PolicyAdministratorChange.Published)
                {
                    // Nothing is written for a policy an administrator published; what is still judged is what the check judges.
                    foreach (var (version, versionRow) in versionRows)
                    {
                        if (versionRow is null)
                        {
                            throw new SeedFailure(
                                $"{policy.Code} v{version.VersionNumber}: the version row is absent, and the policy runs a version an administrator published, " +
                                "so the seed writes nothing for it. Nothing was written for this policy.");
                        }

                        if (PolicyComparison.JudgesEnd(change, policy, version) && EndAction(policy, version, versionRow) != PolicyVersionEnd.None)
                        {
                            throw new SeedFailure(
                                $"{policy.Code} v{version.VersionNumber}: its sprk_inforceto differs from the expected end ({EndDiff(policy, version, versionRow)}), " +
                                "and the policy runs a version an administrator published, so the seed writes nothing for it. Nothing was written for this policy.");
                        }

                        NoteForeignOwner(versionRow, $"{policy.Code} v{version.VersionNumber}");
                    }

                    NoteForeignOwner(row!, $"policy {policy.Code}");
                    _administratorChanges.Add(PolicyComparison.AdministratorChangeNote(policy, change, pointer)!);
                    continue;
                }

                // The ends: a superseded version still open (or created by this run) is stamped; any other end, or an end on the current
                // version, is drift and is never rewritten.
                var stamps = new List<(PolicyVersionEntry Version, string End)>();
                foreach (var (version, versionRow) in versionRows)
                {
                    var end = policy.ExpectedInForceTo(version);
                    var action = versionRow is null
                        ? (end is null ? PolicyVersionEnd.None : PolicyVersionEnd.Stamp)
                        : EndAction(policy, version, versionRow);
                    switch (action)
                    {
                        case PolicyVersionEnd.Stamp:
                            stamps.Add((version, end!));
                            break;
                        case PolicyVersionEnd.Drift:
                            throw new SeedFailure(
                                $"{policy.Code} v{version.VersionNumber}: its sprk_inforceto differs from the expected end ({EndDiff(policy, version, versionRow!)}). " +
                                "A version row is never rewritten: fix it by hand in Dataverse or with the product's publish route. Nothing was written for this policy.");
                    }
                }

                // A NEW policy is created disabled when the stamp cannot evaluate its rule (a read, before the first write).
                string? disabledReason = null;
                if (row is null)
                {
                    var missing = await stampColumns.MissingForAsync(policy.Current.RuleBody, bearerToken).ConfigureAwait(false);
                    if (missing.Count > 0)
                    {
                        disabledReason = string.Join(", ", missing);
                    }
                }

                if (versionRows.Any(v => v.Row is null))
                {
                    // A read, before the first write: the versions' author.
                    await AuthoredByAsync(bearerToken).ConfigureAwait(false);
                }

                // ---- write: policy, versions, ends, then the pointer (the product's publish order, OntologyAdminAuthoringService) ----
                var changed = false;
                if (row is null)
                {
                    await dv.SendAsync(HttpMethod.Post, "sprk_policies", PolicyCreateBody(policy, enabled: disabledReason is null && PoliciesEnabledOnCreate), bearerToken).ConfigureAwait(false);
                    _created.Add(policy.PolicyId);
                    if (disabledReason is not null)
                    {
                        _createdDisabled.Add(policy.PolicyId);
                        _createdDisabledNotes.Add($"{policy.Code} created disabled: {disabledReason}");
                    }
                }
                else
                {
                    if (columnDiffs.Count > 0)
                    {
                        var patch = columnDiffs.ToDictionary(d => d.Column, d => d.Expected, StringComparer.Ordinal);
                        await dv.SendAsync(HttpMethod.Patch, $"sprk_policies({policy.PolicyId:D})", patch, bearerToken).ConfigureAwait(false);
                        changed = true;
                    }

                    NoteForeignOwner(row, $"policy {policy.Code}");
                }

                foreach (var (version, versionRow) in versionRows)
                {
                    if (versionRow is null)
                    {
                        var body = VersionCreateBody(policy, version);
                        body["sprk_AuthoredBy@odata.bind"] = $"/systemusers({(await AuthoredByAsync(bearerToken).ConfigureAwait(false)):D})";
                        await dv.SendAsync(HttpMethod.Post, "sprk_policyversions", body, bearerToken).ConfigureAwait(false);
                        _created.Add(version.VersionId);
                    }
                    else
                    {
                        NoteForeignOwner(versionRow, $"{policy.Code} v{version.VersionNumber}");
                    }
                }

                var ended = new HashSet<Guid>();
                foreach (var (version, end) in stamps)
                {
                    await dv.SendAsync(HttpMethod.Patch, $"sprk_policyversions({version.VersionId:D})",
                        new Dictionary<string, object?> { ["sprk_inforceto"] = end }, bearerToken).ConfigureAwait(false);
                    ended.Add(version.VersionId);
                }

                // The pointer moves last, once the version exists and the old ones are ended.
                if (pointer != policy.Current.VersionId)
                {
                    await dv.SendAsync(HttpMethod.Patch, $"sprk_policies({policy.PolicyId:D})",
                        new Dictionary<string, object?> { ["sprk_CurrentVersion@odata.bind"] = $"/sprk_policyversions({policy.Current.VersionId:D})" }, bearerToken)
                        .ConfigureAwait(false);
                    changed = true;
                }

                if (row is null)
                {
                    _policiesCreated++;
                }
                else if (changed)
                {
                    _policiesUpdated++;
                }
                else
                {
                    _policiesUnchanged++;
                }

                foreach (var version in policy.Versions)
                {
                    if (_created.Contains(version.VersionId))
                    {
                        _versionsCreated++;
                    }
                    else if (ended.Contains(version.VersionId))
                    {
                        _versionsUpdated++;
                    }
                    else
                    {
                        _versionsUnchanged++;
                    }
                }
            }
        }

        /// <summary>
        /// Reads every policy and version back and compares it with the definition, under the same administrator's-change rule as the apply.
        /// The owner, and sprk_enabled = <see cref="PoliciesEnabledOnCreate"/>, only for rows this run created.
        /// </summary>
        internal async Task ReadBackAsync(PolicyDefinition definition, string bearerToken)
        {
            var problems = new List<string>();
            foreach (var policy in definition.Policies)
            {
                var row = await ReadPolicyAsync(policy.PolicyId, bearerToken).ConfigureAwait(false);
                if (row is null)
                {
                    problems.Add($"policy {policy.Code} is absent");
                    continue;
                }

                if (!RuleDomains.IsOntologyPolicy(row.Element))
                {
                    problems.Add(PolicyComparison.DomainRefusal(policy, row.Element));
                    continue;
                }

                var change = await AdministratorChangeAsync(policy, row, bearerToken).ConfigureAwait(false);
                if (!PolicyComparison.JudgesVersions(change))
                {
                    continue;
                }

                var diffs = PolicyComparison.JudgesPolicyColumns(change) ? PolicyDiffs(policy, row).Select(d => d.Text).ToList() : [];
                if (_created.Contains(policy.PolicyId))
                {
                    if (OwnerDiff(row) is { } ownerDiff)
                    {
                        diffs.Add(ownerDiff);
                    }

                    var expectedEnabled = !_createdDisabled.Contains(policy.PolicyId) && PoliciesEnabledOnCreate;
                    if (row.Bool("sprk_enabled") != expectedEnabled)
                    {
                        diffs.Add($"sprk_enabled live='{row.Bool("sprk_enabled")}' expected='{expectedEnabled}' (a row this run created)");
                    }
                }

                if (diffs.Count > 0)
                {
                    problems.Add($"policy {policy.Code}: {string.Join("; ", diffs)}");
                }

                foreach (var version in policy.Versions)
                {
                    var versionRow = await ReadVersionAsync(version.VersionId, bearerToken).ConfigureAwait(false);
                    if (versionRow is null)
                    {
                        problems.Add($"version {policy.Code} v{version.VersionNumber} is absent");
                        continue;
                    }

                    var versionDiffs = PolicyComparison.VersionDiffs(policy, version, VersionSnapshot(versionRow), maps.TryValue, change).ToList();
                    if (_created.Contains(version.VersionId) && OwnerDiff(versionRow) is { } versionOwnerDiff)
                    {
                        versionDiffs.Add(versionOwnerDiff);
                    }

                    if (versionDiffs.Count > 0)
                    {
                        problems.Add($"version {policy.Code} v{version.VersionNumber}: {string.Join(", ", versionDiffs)}");
                    }
                }
            }

            if (problems.Count > 0)
            {
                throw new SeedFailure(
                    $"config/{definition.Source} was written but the read-back does not match the definition ({string.Join("; ", problems)}). A resume writes it again.");
            }
        }

        /// <summary>
        /// The administrator's change on an Ontology policy row (PolicyComparison.AdministratorChangeOf): its statecode, and, when the pointer
        /// names a version outside the definition, that version row as read. A row returned without its statecode is a failure, never "active".
        /// </summary>
        private async Task<PolicyAdministratorChange> AdministratorChangeAsync(PolicyEntry policy, Row row, string bearerToken)
        {
            if (row.Int("statecode") is not { } stateCode)
            {
                throw new SeedFailure($"{policy.Code}: the policy row {policy.PolicyId:D} was read without its statecode, so whether it is retired is unknown. Nothing was written for this policy.");
            }

            var pointer = LiveGuid(row, "_sprk_currentversion_value");
            PolicyVersionRowSnapshot? pointed = null;
            if (stateCode == 0 && PolicyComparison.PointsOutsideTheDefinition(policy, pointer)
                && await ReadVersionAsync(pointer!.Value, bearerToken).ConfigureAwait(false) is { } pointedRow)
            {
                pointed = VersionSnapshot(pointedRow);
            }

            return PolicyComparison.AdministratorChangeOf(policy, stateCode, pointer, pointed);
        }

        private async Task<Row?> ReadPolicyAsync(Guid id, string bearerToken)
            => (await dv.RowsAsync($"sprk_policies?$select={PolicySelect}&$filter=sprk_policyid eq {id:D}", bearerToken).ConfigureAwait(false)).FirstOrDefault();

        private async Task<Row?> ReadVersionAsync(Guid id, string bearerToken)
            => (await dv.RowsAsync($"sprk_policyversions?$select={VersionSelect}&$filter=sprk_policyversionid eq {id:D}", bearerToken).ConfigureAwait(false)).FirstOrDefault();

        private async Task<Guid> AuthoredByAsync(string bearerToken)
        {
            if (_authoredBy is { } known)
            {
                return known;
            }

            var who = await dv.GetAsync("WhoAmI", bearerToken).ConfigureAwait(false);
            if (!who.TryGetProperty("UserId", out var userId) || !Guid.TryParse(userId.GetString(), out var parsed) || parsed == Guid.Empty)
            {
                throw new SeedFailure("GET WhoAmI did not return a UserId; the versions' author cannot be set. Nothing was written for this policy.");
            }

            _authoredBy = parsed;
            return parsed;
        }

        private Dictionary<string, object?> PolicyCreateBody(PolicyEntry p, bool enabled) => new(StringComparer.Ordinal)
        {
            ["sprk_policyid"] = p.PolicyId.ToString("D"),
            ["sprk_name"] = p.Name,
            ["sprk_policycode"] = p.Code,
            ["sprk_shortname"] = p.ShortName,
            ["sprk_lane"] = maps.Value("sprk_policy", "sprk_lane", p.Lane),
            ["sprk_subjecttype"] = maps.Value("sprk_policy", "sprk_subjecttype", p.SubjectType),
            ["sprk_worktype"] = maps.Value("sprk_policy", "sprk_worktype", p.WorkType),
            ["sprk_severity"] = maps.Value("sprk_policy", "sprk_severity", p.Severity),
            ["sprk_priority"] = p.Priority,
            ["sprk_countstowardsuppression"] = p.CountsTowardSuppression,
            ["sprk_enabled"] = enabled,
            ["ownerid@odata.bind"] = $"/teams({teamId:D})",
        };

        private Dictionary<string, object?> VersionCreateBody(PolicyEntry p, PolicyVersionEntry v) => new(StringComparer.Ordinal)
        {
            ["sprk_policyversionid"] = v.VersionId.ToString("D"),
            ["sprk_name"] = $"{p.Code} v{v.VersionNumber}",
            ["sprk_Policy@odata.bind"] = $"/sprk_policies({p.PolicyId:D})",
            ["sprk_versionnumber"] = v.VersionNumber,
            ["sprk_ruletype"] = maps.Value("sprk_policyversion", "sprk_ruletype", v.RuleType),
            ["sprk_rulebody"] = v.RuleBodyCompact,
            ["sprk_shortheadline"] = v.ShortHeadline,
            ["sprk_messagetemplate"] = v.MessageTemplate,
            ["sprk_proposedaction"] = v.ProposedAction,
            ["sprk_decisionplan"] = v.DecisionPlanCompact,
            ["sprk_inforcefrom"] = v.InForceFrom,
            ["ownerid@odata.bind"] = $"/teams({teamId:D})",
        };

        private IReadOnlyList<PolicyColumnDiff> PolicyDiffs(PolicyEntry p, Row row) => PolicyComparison.PolicyDiffs(p, PolicySnapshot(row), maps.TryValue);

        private List<string> VersionDiffs(PolicyEntry p, PolicyVersionEntry v, Row row, bool includeEnd)
            => PolicyComparison.VersionDiffs(p, v, VersionSnapshot(row), maps.TryValue, includeEnd).ToList();

        private static PolicyVersionEnd EndAction(PolicyEntry p, PolicyVersionEntry v, Row row) => PolicyComparison.EndAction(p, v, VersionSnapshot(row));

        private static string EndDiff(PolicyEntry p, PolicyVersionEntry v, Row row) => PolicyComparison.EndDiff(p, v, VersionSnapshot(row));

        private static PolicyRowSnapshot PolicySnapshot(Row r) => new(
            r.Text("sprk_name"), r.Text("sprk_policycode"), r.Text("sprk_shortname"), r.Int("sprk_lane"), r.Int("sprk_subjecttype"),
            r.Int("sprk_worktype"), r.Int("sprk_severity"), r.Int("sprk_priority"), r.Bool("sprk_countstowardsuppression"), r.Bool("sprk_enabled"),
            LiveGuid(r, "_sprk_currentversion_value"), LiveGuid(r, "_ownerid_value"));

        private static PolicyVersionRowSnapshot VersionSnapshot(Row r) => new(
            LiveGuid(r, "_sprk_policy_value"), r.Int("sprk_versionnumber"), r.Int("sprk_ruletype"), r.Text("sprk_rulebody"), r.Text("sprk_decisionplan"),
            r.Text("sprk_messagetemplate"), r.Text("sprk_shortheadline"), r.Text("sprk_proposedaction"), r.Text("sprk_inforceto"), r.Int("statecode"),
            LiveGuid(r, "_ownerid_value"));

        private static Guid? LiveGuid(Row row, string column) => Guid.TryParse(row.Text(column), out var id) ? id : null;

        private string? OwnerDiff(Row row)
            => LiveGuid(row, "_ownerid_value") == teamId ? null : $"ownerid live='{row.Text("_ownerid_value")}' expected='{teamId:D}'";

        private void NoteForeignOwner(Row row, string what)
        {
            if (OwnerDiff(row) is not null)
            {
                _foreignOwned.Add(what);
            }
        }
    }

    /// <summary>
    /// ISS-065: the stamp's attribute metadata, read once per table per run (EntityDefinitions(LogicalName='x')/Attributes). A table the stamp
    /// lacks answers 404 = absent; any other failure, or an answer without attributes, is a <see cref="SeedFailure"/> (fail closed).
    /// </summary>
    private sealed class StampColumns(Session dv)
    {
        private readonly Dictionary<string, HashSet<string>?> _byTable = new(StringComparer.Ordinal);

        /// <summary>
        /// What of <paramref name="ruleBody"/> the stamp lacks, each as "table.column missing" or "table missing": the subject, and every
        /// column the body reads (the PredicateCompiler's read set: the subject's when / threshold.field, each clause's filter columns and
        /// join path). Empty when the stamp can evaluate the rule.
        /// </summary>
        internal async Task<List<string>> MissingForAsync(JsonNode ruleBody, string bearerToken)
        {
            var reads = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var missing = new List<string>();
            if (ruleBody is not JsonObject body || body["subject"] is not JsonValue subjectValue || !subjectValue.TryGetValue<string>(out var subject)
                || string.IsNullOrWhiteSpace(subject))
            {
                return ["the rule body names no subject table"];
            }

            void Read(string table, string? column)
            {
                if (!reads.TryGetValue(table, out var columns))
                {
                    reads[table] = columns = [];
                }

                if (column is not null && !columns.Contains(column, StringComparer.Ordinal))
                {
                    columns.Add(column);
                }
            }

            static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

            Read(subject, null);
            if (body["when"] is JsonObject when)
            {
                foreach (var field in when)
                {
                    Read(subject, field.Key);
                }
            }

            if (body["threshold"] is JsonObject threshold && Text(threshold["field"]) is { } thresholdField)
            {
                Read(subject, thresholdField);
            }

            if (body["all"] is JsonArray clauses)
            {
                foreach (var clause in clauses.OfType<JsonObject>())
                {
                    var related = Text(clause["exists"]) ?? Text(clause["notExists"]);
                    if (related is null)
                    {
                        continue;
                    }

                    Read(related, null);
                    if (clause["filter"] is JsonObject filter)
                    {
                        foreach (var field in filter)
                        {
                            Read(related, field.Key);
                        }
                    }

                    if (Text(clause["path"]) is { } path)
                    {
                        Read(related, path);
                    }
                }
            }

            foreach (var (table, columns) in reads)
            {
                var live = await OfAsync(table, bearerToken).ConfigureAwait(false);
                if (live is null)
                {
                    missing.Add($"{table} missing");
                    continue;
                }

                missing.AddRange(columns.Where(c => !live.Contains(c)).Select(c => $"{table}.{c} missing"));
            }

            // ISS-071 (#3755): a row a filter names by id (POL-COMMIT-BUDGET's two triage categories) must exist on the stamp, or the
            // rule matches nothing it was written for. A lookup column whose filter holds ids is checked against its target table.
            var idRefs = new List<(string Table, string Column, Guid Id)>();
            void Ids(string table, string column, JsonNode? value)
            {
                foreach (var id in GuidsIn(value))
                {
                    if (!idRefs.Contains((table, column, id)))
                    {
                        idRefs.Add((table, column, id));
                    }
                }
            }

            if (body["when"] is JsonObject subjectFilter)
            {
                foreach (var field in subjectFilter)
                {
                    Ids(subject, field.Key, field.Value);
                }
            }

            if (body["all"] is JsonArray idClauses)
            {
                foreach (var clause in idClauses.OfType<JsonObject>())
                {
                    if ((Text(clause["exists"]) ?? Text(clause["notExists"])) is { } related && clause["filter"] is JsonObject filter)
                    {
                        foreach (var field in filter)
                        {
                            Ids(related, field.Key, field.Value);
                        }
                    }
                }
            }

            foreach (var group in idRefs.GroupBy(r => (r.Table, r.Column)))
            {
                var (table, column) = group.Key;
                if (missing.Contains($"{table} missing") || missing.Contains($"{table}.{column} missing"))
                {
                    continue;   // already named; its rows cannot be checked through a column the stamp lacks
                }

                var targets = await LookupTargetsAsync(table, column, bearerToken).ConfigureAwait(false);
                if (targets.Count == 0)
                {
                    continue;   // not a lookup: an id-valued column of the table itself, nothing to resolve
                }

                var present = new HashSet<Guid>();
                foreach (var target in targets)
                {
                    present.UnionWith(await PresentIdsAsync(target, group.Select(r => r.Id).ToList(), bearerToken).ConfigureAwait(false));
                }

                missing.AddRange(group.Where(r => !present.Contains(r.Id))
                    .Select(r => $"{table}.{column} names {string.Join(" or ", targets.Select(t => t.Table))} row {r.Id:D}, which is missing"));
            }

            return missing;
        }

        /// <summary>Every id a filter value holds: a GUID string, or GUID strings in an array or under an operator.</summary>
        private static IEnumerable<Guid> GuidsIn(JsonNode? node) => node switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) && Guid.TryParse(text, CultureInfo.InvariantCulture, out var id) => [id],
            JsonArray array => array.SelectMany(GuidsIn),
            JsonObject operators => operators.SelectMany(o => GuidsIn(o.Value)),
            _ => [],
        };

        private readonly Dictionary<string, List<(string Table, string EntitySet, string PrimaryKey)>> _lookupTargets = new(StringComparer.Ordinal);

        /// <summary>
        /// The tables a lookup column points at (its many-to-one relationships), each with its entity set and key; empty when the column
        /// is not a lookup. Read once per column per run; any failure is a <see cref="SeedFailure"/> (fail closed).
        /// </summary>
        private async Task<List<(string Table, string EntitySet, string PrimaryKey)>> LookupTargetsAsync(string table, string column, string bearerToken)
        {
            var key = $"{table}.{column}";
            if (_lookupTargets.TryGetValue(key, out var known))
            {
                return known;
            }

            var targets = new List<(string Table, string EntitySet, string PrimaryKey)>();
            if (IsLogicalName(table) && IsLogicalName(column))
            {
                var relationships = await dv.GetAsync(
                    $"EntityDefinitions(LogicalName='{table}')/ManyToOneRelationships?$select=ReferencedEntity,ReferencedAttribute&$filter=ReferencingAttribute eq '{column}'",
                    bearerToken).ConfigureAwait(false);
                if (!relationships.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                {
                    throw new SeedFailure($"the relationships of '{table}.{column}' returned no value array, so whether the rows its rule names exist is unknown. Nothing was written for this policy.");
                }

                foreach (var relationship in value.EnumerateArray())
                {
                    var target = relationship.TryGetProperty("ReferencedEntity", out var t) ? t.GetString() : null;
                    var primaryKey = relationship.TryGetProperty("ReferencedAttribute", out var k) ? k.GetString() : null;
                    if (target is null || primaryKey is null || !IsLogicalName(target) || !IsLogicalName(primaryKey))
                    {
                        throw new SeedFailure($"a relationship of '{table}.{column}' names no readable target table or key. Nothing was written for this policy.");
                    }

                    var definition = await dv.GetAsync($"EntityDefinitions(LogicalName='{target}')?$select=EntitySetName", bearerToken).ConfigureAwait(false);
                    var entitySet = definition.TryGetProperty("EntitySetName", out var set) ? set.GetString() : null;
                    if (entitySet is null || !IsLogicalName(entitySet))
                    {
                        throw new SeedFailure($"the table '{target}' returned no entity set name. Nothing was written for this policy.");
                    }

                    targets.Add((target, entitySet, primaryKey));
                }
            }

            _lookupTargets[key] = targets;
            return targets;
        }

        /// <summary>Which of <paramref name="ids"/> the target table holds (any state).</summary>
        private async Task<HashSet<Guid>> PresentIdsAsync(
            (string Table, string EntitySet, string PrimaryKey) target, IReadOnlyList<Guid> ids, string bearerToken)
        {
            var filter = string.Join(" or ", ids.Select(id => $"{target.PrimaryKey} eq {id:D}"));
            var root = await dv.GetAsync($"{target.EntitySet}?$select={target.PrimaryKey}&$filter={Uri.EscapeDataString(filter)}", bearerToken).ConfigureAwait(false);
            if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                throw new SeedFailure($"GET {target.EntitySet} returned no value array, so whether the rows a rule names exist is unknown. Nothing was written for this policy.");
            }

            var present = new HashSet<Guid>();
            foreach (var row in value.EnumerateArray())
            {
                if (row.TryGetProperty(target.PrimaryKey, out var id) && Guid.TryParse(id.GetString(), CultureInfo.InvariantCulture, out var parsed))
                {
                    present.Add(parsed);
                }
            }

            return present;
        }

        private static bool IsLogicalName(string name) => name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

        /// <summary>The logical names of the table's attributes (case-insensitive), or null when the stamp has no such table (404).</summary>
        private async Task<HashSet<string>?> OfAsync(string table, string bearerToken)
        {
            if (_byTable.TryGetValue(table, out var known))
            {
                return known;
            }

            HashSet<string>? columns = null;
            // A logical name only: it goes into the request path (a definition is embedded, but never trust a name into a URL).
            if (table.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                var metadata = await dv.GetOrNullAsync($"EntityDefinitions(LogicalName='{table}')/Attributes?$select=LogicalName", bearerToken).ConfigureAwait(false);
                if (metadata is { } root)
                {
                    if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                    {
                        throw new SeedFailure($"the attribute metadata of '{table}' returned no value array, so whether its columns exist is unknown. Nothing was written for this policy.");
                    }

                    columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var attribute in value.EnumerateArray())
                    {
                        if (attribute.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String)
                        {
                            columns.Add(name.GetString()!);
                        }
                    }

                    if (columns.Count == 0)
                    {
                        // A table always has attributes (at least its key): an empty list is unreadable, never "every column is missing".
                        throw new SeedFailure($"the attribute metadata of '{table}' listed no attribute, so whether its columns exist is unknown. Nothing was written for this policy.");
                    }
                }
            }

            _byTable[table] = columns;
            return columns;
        }
    }

    /// <summary>The label -> value maps of the five live picklist columns the policies use.</summary>
    private sealed class OptionMaps
    {
        private readonly Dictionary<string, Dictionary<string, int>> _maps = new(StringComparer.Ordinal);

        internal static async Task<OptionMaps> ReadAsync(Session dv, string bearerToken)
        {
            var maps = new OptionMaps();
            foreach (var (entity, column) in PolicyLiveRead.OptionColumns)
            {
                var metadata = await dv.GetAsync(PolicyLiveRead.OptionMetadataPath(entity, column), bearerToken).ConfigureAwait(false);
                // An empty or absent option set leaves an empty map: every definition label is then reported missing (a failure).
                maps._maps[Key(entity, column)] = PolicyLiveRead.ParseOptions(metadata)
                    ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            return maps;
        }

        /// <summary>The option value of a label, or null when the live column lacks it (the comparison then reports a difference).</summary>
        internal int? TryValue(string entity, string column, string? label)
            => label is not null && _maps[Key(entity, column)].TryGetValue(label, out var value) ? value : null;

        /// <summary>The option value of a label (case-insensitive, as a PowerShell hashtable); null for a null label.</summary>
        internal int? Value(string entity, string column, string? label)
            => label is null ? null : _maps[Key(entity, column)].TryGetValue(label, out var value) ? value : throw new SeedFailure($"option '{label}' is not on {entity}.{column}.");

        /// <summary>Every label of the definitions that its live column lacks (the script's lint: "is not on the live column").</summary>
        internal List<string> Check(IReadOnlyList<PolicyDefinition> definitions)
        {
            var problems = new List<string>();
            void Require(string where, string entity, string column, string label)
            {
                if (!_maps[Key(entity, column)].ContainsKey(label))
                {
                    problems.Add($"{where}: {column} '{label}' is not on the live column {entity}.{column} (live: {string.Join(", ", _maps[Key(entity, column)].Keys.Order(StringComparer.Ordinal))})");
                }
            }

            foreach (var definition in definitions)
            {
                foreach (var policy in definition.Policies)
                {
                    var at = $"config/{definition.Source} {policy.Code}";
                    Require(at, "sprk_policy", "sprk_lane", policy.Lane);
                    Require(at, "sprk_policy", "sprk_subjecttype", policy.SubjectType);
                    if (policy.WorkType is not null)
                    {
                        Require(at, "sprk_policy", "sprk_worktype", policy.WorkType);
                    }

                    Require(at, "sprk_policy", "sprk_severity", policy.Severity);
                    foreach (var version in policy.Versions)
                    {
                        Require($"{at} v{version.VersionNumber}", "sprk_policyversion", "sprk_ruletype", version.RuleType);
                    }
                }
            }

            return problems;
        }

        private static string Key(string entity, string column) => entity + "." + column;
    }

    /// <summary>
    /// One Dataverse environment. The caller's token is a parameter of every request, never held here. Failures are
    /// <see cref="SeedFailure"/>s with the request named.
    /// </summary>
    private sealed class Session(HttpClient httpClient, Uri envUri, CancellationToken cancellationToken)
    {
        internal async Task<JsonElement> GetAsync(string relative, string bearerToken)
            => await GetCoreAsync(relative, bearerToken, notFoundIsNull: false).ConfigureAwait(false) ?? throw new InvalidOperationException("unreachable: a 404 is a failure here");

        /// <summary>A GET whose 404 answers null (the thing asked for does not exist); every other non-success is a <see cref="SeedFailure"/>.</summary>
        internal Task<JsonElement?> GetOrNullAsync(string relative, string bearerToken) => GetCoreAsync(relative, bearerToken, notFoundIsNull: true);

        private async Task<JsonElement?> GetCoreAsync(string relative, string bearerToken, bool notFoundIsNull)
        {
            var uri = new Uri(envUri, Api + relative);
            try
            {
                using var request = FixedGridConfigurationDefinition.BuildRequest(HttpMethod.Get, uri, bearerToken);
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (notFoundIsNull && response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new SeedFailure($"GET {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {FixedGridConfigurationDefinition.Truncate(text)}");
                }

                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                throw new SeedFailure($"GET {uri.AbsolutePath} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>The rows of a collection query. A response without a value array is unreadable, never "no rows".</summary>
        internal async Task<List<Row>> RowsAsync(string relative, string bearerToken)
        {
            var root = await GetAsync(relative, bearerToken).ConfigureAwait(false);
            if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                throw new SeedFailure($"GET {Api}{relative.Split('?')[0]} returned no value array.");
            }

            return value.EnumerateArray().Select(e => new Row(e)).ToList();
        }

        /// <summary>
        /// A POST, or a PATCH of an existing row. Every PATCH carries <c>If-Match: *</c>: an update only, so a row deleted since it was
        /// read is answered 412 and is never re-created by an upsert.
        /// </summary>
        internal async Task SendAsync(HttpMethod method, string relative, IDictionary<string, object?> body, string bearerToken)
        {
            var uri = new Uri(envUri, Api + relative);
            try
            {
                using var request = FixedGridConfigurationDefinition.BuildRequest(method, uri, bearerToken);
                if (method == HttpMethod.Patch)
                {
                    request.Headers.TryAddWithoutValidation("If-Match", "*");
                }

                request.Content = JsonContent.Create(body);
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    throw new SeedFailure($"{method} {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {FixedGridConfigurationDefinition.Truncate(text)}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new SeedFailure($"{method} {uri.AbsolutePath} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>A Dataverse row as read; a column the response lacks or holds as null reads as null.</summary>
    private sealed class Row(JsonElement element)
    {
        /// <summary>The row as read, for <see cref="RuleDomains.IsOntologyPolicy"/>.</summary>
        internal JsonElement Element => element;

        internal string? Text(string column) => element.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        internal int? Int(string column)
            => element.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var number) ? number : null;

        internal bool? Bool(string column)
            => element.TryGetProperty(column, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    }

    /// <summary>A refusal the seed reports as <see cref="AppConfigSeederStatus.Failed"/> with this message.</summary>
    private sealed class SeedFailure(string message) : Exception(message);
}
