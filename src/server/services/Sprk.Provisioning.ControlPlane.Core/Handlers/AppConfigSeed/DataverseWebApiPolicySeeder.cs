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
//   5. Per definition, per policy (the script's order): policy row (absent -> POST; present -> PATCH what differs), each
//      version row (absent -> POST; present -> immutable), end the superseded versions, THEN move sprk_currentversion.
//   6. Read every policy and version back and compare; any difference -> Failed.
//
// SEMANTICS (kept from the script)
//   - A policy is created with sprk_enabled = PoliciesEnabledOnCreate (true). sprk_enabled is NEVER written on an existing row: an
//     administrator may have turned a policy off, and the seed must not turn it back on.
//     DELIBERATE DIFFERENCE FROM scripts/Apply-DoLanePolicies.ps1, which creates rows DISABLED for dev authoring (the author reviews
//     before enabling). A new stamp gets its policies enabled so the Worklist shows items without a manual step. That default is
//     PENDING THE OWNER'S DECISION: it is the single constant PoliciesEnabledOnCreate, so changing it is a one-line edit (the tests
//     read the constant, not a literal).
//   - An existing row is never re-owned. A row owned by someone else is named in the result text (not a failure); the owner
//     is checked on read-back only for rows this run created.
//   - A version row is immutable (FR-49): a body, plan, template, headline or proposed action that differs, a policy bind or
//     number that differs, or a deactivated row is Failed ("add a new version entry"), never rewritten. The ONE write to an
//     existing version is sprk_inforceto of a superseded version, stamped with the next version's inForceFrom when empty;
//     any other end, or an end on the current version, is Failed.
//   - The policy fields the seed manages on an existing row are name, short name, lane, subject type, work type, severity,
//     priority and counts-toward-suppression; only the ones that differ are patched.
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
//   - Existing: DataverseWebApiWorklistConfigSeeder / DataverseWebApiReferenceDataSeeder / ...FieldMappingSeeder each own one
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
    /// them disabled), and the default is pending the owner's decision. Never applied to an existing row.
    /// </summary>
    public const bool PoliciesEnabledOnCreate = true;

    private const string Api = "/api/data/v9.2/";
    private const string OwnerTeamLabel = "restricted-content owner team";
    private const int MemberReadLimit = 5;

    private const string PolicySelect =
        "sprk_policyid,sprk_name,sprk_policycode,sprk_shortname,sprk_lane,sprk_subjecttype,sprk_worktype,sprk_severity,sprk_priority," +
        "sprk_countstowardsuppression,sprk_enabled,statecode,_sprk_currentversion_value,_ownerid_value";

    private const string VersionSelect =
        "sprk_policyversionid,sprk_name,_sprk_policy_value,sprk_versionnumber,sprk_ruletype,sprk_rulebody,sprk_shortheadline," +
        "sprk_messagetemplate,sprk_proposedaction,sprk_decisionplan,sprk_inforcefrom,sprk_inforceto,statecode,_ownerid_value";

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

        var dataverse = new Session(_httpClient, envUri, token, cancellationToken);
        try
        {
            var maps = await OptionMaps.ReadAsync(dataverse).ConfigureAwait(false);
            var labelProblems = maps.Check(definitions);
            if (labelProblems.Count > 0)
            {
                throw new SeedFailure(
                    $"{labelProblems.Count} option label(s) of the definitions are not on the live columns: " + string.Join("; ", labelProblems) +
                    ". Nothing was written: fix the definition or the environment's option sets.");
            }

            await CheckOwnerTeamAsync(dataverse, teamId).ConfigureAwait(false);

            var run = new ApplyRun(dataverse, maps, teamId);
            foreach (var definition in definitions)
            {
                await run.ApplyAsync(definition).ConfigureAwait(false);
            }

            foreach (var definition in definitions)
            {
                await run.ReadBackAsync(definition).ConfigureAwait(false);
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
    private static async Task CheckOwnerTeamAsync(Session dataverse, Guid teamId)
    {
        var teams = await dataverse.RowsAsync($"teams?$select=teamid,teamtype,isdefault&$filter=teamid eq {teamId:D}").ConfigureAwait(false);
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

        var members = await dataverse.RowsAsync($"teammemberships?$select=systemuserid&$filter=teamid eq {teamId:D}&$top={MemberReadLimit}").ConfigureAwait(false);
        if (members.Count > 0)
        {
            throw new SeedFailure($"the {OwnerTeamLabel} {teamId:D} has a member; a restricted-content owner team must have none. Nothing was written.");
        }
    }

    /// <summary>The policy and version work of one seed run: counts, the rows this run created and the rows owned by someone else.</summary>
    private sealed class ApplyRun(Session dv, OptionMaps maps, Guid teamId)
    {
        private readonly HashSet<Guid> _created = [];
        private readonly List<string> _foreignOwned = [];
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
                $"policies {_policiesCreated} created, {_policiesUpdated} updated, {_policiesUnchanged} unchanged; " +
                $"versions {_versionsCreated} created, {_versionsUpdated} updated, {_versionsUnchanged} unchanged; " +
                "read-back equals the definitions. " + (PoliciesEnabledOnCreate
                    ? "Created policies are ENABLED (sprk_enabled = Yes); an existing row's sprk_enabled is never written."
                    : "Created policies are DISABLED (sprk_enabled = No): the owner enables each after review; an existing row's sprk_enabled is never written.");
            if (_foreignOwned.Count > 0)
            {
                text += $" {_foreignOwned.Count} existing row(s) are owned by someone other than the {OwnerTeamLabel} and were not re-owned: {string.Join(", ", _foreignOwned)}.";
            }

            return text;
        }

        internal async Task ApplyAsync(PolicyDefinition definition)
        {
            foreach (var policy in definition.Policies)
            {
                var createdPolicy = false;
                var changed = false;
                var row = await ReadPolicyAsync(policy.PolicyId).ConfigureAwait(false);
                if (row is null)
                {
                    await dv.SendAsync(HttpMethod.Post, "sprk_policies", PolicyCreateBody(policy)).ConfigureAwait(false);
                    _created.Add(policy.PolicyId);
                    createdPolicy = true;
                }
                else
                {
                    var diffs = PolicyDiffs(policy, row).Where(d => d.Column != "sprk_currentversion").ToList();
                    if (diffs.Any(d => d.Column == "sprk_policycode"))
                    {
                        throw new SeedFailure(
                            $"{policy.Code}: the policy row {policy.PolicyId:D} has {diffs.First(d => d.Column == "sprk_policycode").Text}. The code is the policy's identity and is never rewritten.");
                    }

                    if (diffs.Count > 0)
                    {
                        var patch = diffs.ToDictionary(d => d.Column, d => d.Expected, StringComparer.Ordinal);
                        await dv.SendAsync(HttpMethod.Patch, $"sprk_policies({policy.PolicyId:D})", patch).ConfigureAwait(false);
                        changed = true;
                    }

                    NoteForeignOwner(row, $"policy {policy.Code}");
                }

                foreach (var version in policy.Versions)
                {
                    var versionRow = await ReadVersionAsync(version.VersionId).ConfigureAwait(false);
                    if (versionRow is null)
                    {
                        var body = VersionCreateBody(policy, version);
                        body["sprk_AuthoredBy@odata.bind"] = $"/systemusers({(await AuthoredByAsync().ConfigureAwait(false)):D})";
                        await dv.SendAsync(HttpMethod.Post, "sprk_policyversions", body).ConfigureAwait(false);
                        _created.Add(version.VersionId);
                    }
                    else
                    {
                        // sprk_inforceto is judged in the end pass below (stamped when it is the allowed write, drift otherwise).
                        var diffs = VersionDiffs(policy, version, versionRow, includeEnd: false);
                        if (diffs.Count > 0)
                        {
                            throw new SeedFailure(
                                $"{policy.Code} v{version.VersionNumber}: the live version differs from the definition ({string.Join(", ", diffs)}). " +
                                "A published version is immutable (FR-49): add a NEW version entry instead of editing this one.");
                        }

                        NoteForeignOwner(versionRow, $"{policy.Code} v{version.VersionNumber}");
                    }
                }

                // End the superseded versions after the new version exists and before the pointer moves (the product's publish order,
                // OntologyAdminAuthoringService): sprk_inforceto = the next version's inForceFrom, only where it is still empty.
                var ended = new HashSet<Guid>();
                foreach (var version in policy.Versions)
                {
                    var next = policy.NextAfter(version);
                    if (next is null)
                    {
                        continue;
                    }

                    var versionRow = await ReadVersionAsync(version.VersionId).ConfigureAwait(false)
                        ?? throw new SeedFailure($"{policy.Code} v{version.VersionNumber}: the version row is absent after it was created.");
                    if (await ReadVersionAsync(next.VersionId).ConfigureAwait(false) is null)
                    {
                        throw new SeedFailure($"{policy.Code} v{next.VersionNumber}: the version row is absent after it was created.");
                    }

                    switch (EndAction(policy, version, versionRow))
                    {
                        case PolicyVersionEnd.Stamp:
                            await dv.SendAsync(HttpMethod.Patch, $"sprk_policyversions({version.VersionId:D})",
                                new Dictionary<string, object?> { ["sprk_inforceto"] = next.InForceFrom }).ConfigureAwait(false);
                            ended.Add(version.VersionId);
                            break;
                        case PolicyVersionEnd.Drift:
                            throw new SeedFailure(
                                $"{policy.Code} v{version.VersionNumber}: its sprk_inforceto differs from the expected end ({EndDiff(policy, version, versionRow)}). " +
                                "A version row is never rewritten: fix it by hand in Dataverse or with the product's publish route.");
                    }
                }

                // The pointer moves only once the version exists.
                var live = await ReadPolicyAsync(policy.PolicyId).ConfigureAwait(false)
                    ?? throw new SeedFailure($"{policy.Code}: the policy row is absent after it was created.");
                if (LiveGuid(live, "_sprk_currentversion_value") != policy.Current.VersionId)
                {
                    await dv.SendAsync(HttpMethod.Patch, $"sprk_policies({policy.PolicyId:D})",
                        new Dictionary<string, object?> { ["sprk_CurrentVersion@odata.bind"] = $"/sprk_policyversions({policy.Current.VersionId:D})" }).ConfigureAwait(false);
                    changed = true;
                }

                if (createdPolicy)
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

        /// <summary>Reads every policy and version back and compares it with the definition (the owner only for rows this run created).</summary>
        internal async Task ReadBackAsync(PolicyDefinition definition)
        {
            var problems = new List<string>();
            foreach (var policy in definition.Policies)
            {
                var row = await ReadPolicyAsync(policy.PolicyId).ConfigureAwait(false);
                if (row is null)
                {
                    problems.Add($"policy {policy.Code} is absent");
                    continue;
                }

                var diffs = PolicyDiffs(policy, row).Select(d => d.Text).ToList();
                if (_created.Contains(policy.PolicyId) && OwnerDiff(row) is { } ownerDiff)
                {
                    diffs.Add(ownerDiff);
                }

                if (diffs.Count > 0)
                {
                    problems.Add($"policy {policy.Code}: {string.Join("; ", diffs)}");
                }

                foreach (var version in policy.Versions)
                {
                    var versionRow = await ReadVersionAsync(version.VersionId).ConfigureAwait(false);
                    if (versionRow is null)
                    {
                        problems.Add($"version {policy.Code} v{version.VersionNumber} is absent");
                        continue;
                    }

                    var versionDiffs = VersionDiffs(policy, version, versionRow, includeEnd: true);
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

        private async Task<Row?> ReadPolicyAsync(Guid id)
            => (await dv.RowsAsync($"sprk_policies?$select={PolicySelect}&$filter=sprk_policyid eq {id:D}").ConfigureAwait(false)).FirstOrDefault();

        private async Task<Row?> ReadVersionAsync(Guid id)
            => (await dv.RowsAsync($"sprk_policyversions?$select={VersionSelect}&$filter=sprk_policyversionid eq {id:D}").ConfigureAwait(false)).FirstOrDefault();

        private async Task<Guid> AuthoredByAsync()
        {
            if (_authoredBy is { } known)
            {
                return known;
            }

            var who = await dv.GetAsync("WhoAmI").ConfigureAwait(false);
            if (!who.TryGetProperty("UserId", out var userId) || !Guid.TryParse(userId.GetString(), out var parsed) || parsed == Guid.Empty)
            {
                throw new SeedFailure("GET WhoAmI did not return a UserId; the versions' author cannot be set. Nothing further was written.");
            }

            _authoredBy = parsed;
            return parsed;
        }

        private Dictionary<string, object?> PolicyCreateBody(PolicyEntry p) => new(StringComparer.Ordinal)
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
            ["sprk_enabled"] = PoliciesEnabledOnCreate,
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

    /// <summary>The label -> value maps of the five live picklist columns the policies use.</summary>
    private sealed class OptionMaps
    {
        private static readonly (string Entity, string Column)[] Columns =
        [
            ("sprk_policy", "sprk_lane"),
            ("sprk_policy", "sprk_subjecttype"),
            ("sprk_policy", "sprk_worktype"),
            ("sprk_policy", "sprk_severity"),
            ("sprk_policyversion", "sprk_ruletype"),
        ];

        private readonly Dictionary<string, Dictionary<string, int>> _maps = new(StringComparer.Ordinal);

        internal static async Task<OptionMaps> ReadAsync(Session dv)
        {
            var maps = new OptionMaps();
            foreach (var (entity, column) in Columns)
            {
                var metadata = await dv.GetAsync(
                    $"EntityDefinitions(LogicalName='{entity}')/Attributes(LogicalName='{column}')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata" +
                    "?$select=LogicalName&$expand=OptionSet($select=Options)").ConfigureAwait(false);
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (metadata.TryGetProperty("OptionSet", out var optionSet) && optionSet.ValueKind == JsonValueKind.Object
                    && optionSet.TryGetProperty("Options", out var options) && options.ValueKind == JsonValueKind.Array)
                {
                    foreach (var option in options.EnumerateArray())
                    {
                        if (option.TryGetProperty("Value", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
                            && option.TryGetProperty("Label", out var label) && label.ValueKind == JsonValueKind.Object
                            && label.TryGetProperty("UserLocalizedLabel", out var localized) && localized.ValueKind == JsonValueKind.Object
                            && localized.TryGetProperty("Label", out var text) && text.GetString() is { Length: > 0 } labelText)
                        {
                            map.TryAdd(labelText, number);
                        }
                    }
                }

                maps._maps[Key(entity, column)] = map;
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

    /// <summary>One Dataverse environment and the caller's token for the run. Failures are <see cref="SeedFailure"/>s with the request named.</summary>
    private sealed class Session(HttpClient httpClient, Uri envUri, string bearerToken, CancellationToken cancellationToken)
    {
        internal async Task<JsonElement> GetAsync(string relative)
        {
            var uri = new Uri(envUri, Api + relative);
            try
            {
                using var request = WorklistGridConfiguration.BuildRequest(HttpMethod.Get, uri, bearerToken);
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new SeedFailure($"GET {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {WorklistGridConfiguration.Truncate(text)}");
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
        internal async Task<List<Row>> RowsAsync(string relative)
        {
            var root = await GetAsync(relative).ConfigureAwait(false);
            if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                throw new SeedFailure($"GET {Api}{relative.Split('?')[0]} returned no value array.");
            }

            return value.EnumerateArray().Select(e => new Row(e)).ToList();
        }

        internal async Task SendAsync(HttpMethod method, string relative, IDictionary<string, object?> body)
        {
            var uri = new Uri(envUri, Api + relative);
            try
            {
                using var request = WorklistGridConfiguration.BuildRequest(method, uri, bearerToken);
                request.Content = JsonContent.Create(body);
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    throw new SeedFailure($"{method} {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {WorklistGridConfiguration.Truncate(text)}");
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
        internal string? Text(string column) => element.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        internal int? Int(string column)
            => element.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var number) ? number : null;

        internal bool? Bool(string column)
            => element.TryGetProperty(column, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    }

    /// <summary>A refusal the seed reports as <see cref="AppConfigSeederStatus.Failed"/> with this message.</summary>
    private sealed class SeedFailure(string message) : Exception(message);
}
