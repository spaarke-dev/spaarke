// -----------------------------------------------------------------------------
// DataverseWebApiDocketingSettingsSeeder.cs
//
// spaarke-rules-engine-r1 task 304 (FR-15): H12b scope "docketing-settings". Seeds the Docketing domain's settings policy DK-SETTINGS on a
// new customer environment: one sprk_policy row (sprk_domain = Docketing 100000002) and its version 1 (sprk_ruletype = DocketingSettings
// 100000022, the SYSTEM rule type), whose rule body is content/docketing/settings/default-settings.json (task 303; embedded, one source).
// docs/data-model/sprk_rulesimulation.md "The docketing settings rows" is the row contract:
//   - sprk_policycode DK-SETTINGS (every docketing policy code has the DK- prefix);
//   - the six domain-conditional required columns (lane, subject type, priority, message template, proposed action, short headline) are
//     EMPTY (Q6: the domain filter of every Signals reader drops the row first), and sprk_ruleset, sprk_matter, sprk_tenant,
//     sprk_severity, sprk_worktype, sprk_shortname, sprk_countstowardsuppression and the version's sprk_procedureversion are never set;
//   - no sprk_procedureassignment row is ever written (L-1).
//
// IDEMPOTENT, NEVER OVERWRITING: the settings are the customer's (the settings service of task 418 writes every later version through
// the product's publish route and owns sprk_currentversion and sprk_inforceto on DK- rows, ontology-r1 Q5 condition (a)). This seed only
// supplies version 1 where the stamp has none:
//   - no DK-SETTINGS policy        -> create the policy, version 1 and the pointer, read them back;
//   - a policy with a current version -> nothing is written (a newer version an administrator published wins; so does a retired policy);
//   - OUR policy row with no pointer (an earlier run stopped half-way) -> create what is missing (version 1 if absent) and set the
//     pointer, in the product's publish order (version, then pointer);
//   - the code held by another domain's row, two matching rows, or a row with no pointer that is not ours -> Failed, nothing written.
// Both ids are version-5 UUIDs in the rules engine's own namespace (ReleaseManifestRow.RowIdNamespace, never the procedure-assignment
// one), so a re-run finds its rows and two runs cannot create two. A policy found by CODE under another id is left as it is.
//
// ORDER OF WORK (every check is a read, before the first write)
//   1. Lint the default settings (a JSON object, schemaVersion, manualValuesWin true, at most 100,000 characters) -> Failed.
//   2. InterStepState.RestrictedContentOwnerTeamId present and a GUID -> Failed.
//   3. The live option sets: Docketing (sprk_policy.sprk_domain 100000002) and DocketingSettings (sprk_policyversion.sprk_ruletype 100000022).
//      BOTH absent = a stamp that predates the rules-engine schema: the scope is SKIPPED (AppConfigSeederStatus.Deferred, logged; H12b counts it
//      as success and records it per scope) naming scripts/rules/Deploy-RulesPolicyStoreSchema.ps1, so provisioning never breaks on it. ONE absent
//      (a half-applied schema), or a DK-SETTINGS row already present while both are absent -> Failed, nothing written.
//   4. The owner team, re-read by id: it exists, is an Owner team, is not a default team and has no member (the rows are owned by it from
//      here on, exactly as the ontology policies; nobody edits them but through the settings service). The same rule as DataverseWebApiPolicySeeder.
//   5. Read the rows by code or id, judge, then write and read back (version author = the application user, as the product records it).
//
// WHY A NEW SEEDER (CLAUDE.md section 11):
//   - Existing: DataverseWebApiPolicySeeder seeds the ONTOLOGY policies: it fails any row whose domain is not empty or Ontology, requires
//     lane / subject type / severity labels and rule-body column checks for every definition, and read-backs every row against them.
//   - Extension: letting it write a Docketing row would branch every one of those steps, and put a Docketing failure into the Ontology
//     scope's result (and its 10-seeder DI order and exact-request tests). This scope reuses the scope seam, options, credential idiom and
//     request helpers and carries only the rules of this one row.
//   - Cost of doing nothing: a provisioned stamp has no DK-SETTINGS policy, so the rules engine (task 418's settings service, the
//     executor, the sweeps) finds no settings and the kill switches, profile and field-write defaults are undefined until an operator
//     creates the row by hand.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>H12b <see cref="IAppConfigSeeder"/> for the Docketing settings policy <c>DK-SETTINGS</c> (task 304).</summary>
public sealed class DataverseWebApiDocketingSettingsSeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls.</summary>
    public const string HttpClientName = "H12b.DataverseWebApiDocketingSettingsSeeder";

    /// <summary>The settings policy's <c>sprk_policycode</c>.</summary>
    public const string PolicyCode = "DK-SETTINGS";

    /// <summary>The embedded <c>content/docketing/settings/default-settings.json</c> (Sprk.Provisioning.ControlPlane.Core.csproj).</summary>
    internal const string DefaultSettingsResourceName = "Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.DocketingSettings.default-settings.json";

    /// <summary><c>sprk_policy.sprk_name</c>.</summary>
    internal const string PolicyName = "Docketing settings";

    /// <summary><c>sprk_policyversion.sprk_ruletype</c> DocketingSettings (the Docketing system rule type, task 302; RuleType.DocketingSettings in the BFF).</summary>
    internal const int RuleTypeDocketingSettings = 100000022;

    /// <summary>The column limit of <c>sprk_rulebody</c> (the settings schema's limit).</summary>
    internal const int RuleBodyMaxLength = 100_000;

    /// <summary>
    /// Version 1 is in force from this instant (<c>sprk_inforcefrom</c>): a fixed past instant, so the row is the same on every run and
    /// the settings service's "version in force now" read finds it at once.
    /// </summary>
    internal const string VersionOneInForceFrom = "2026-01-01T00:00:00Z";

    /// <summary>
    /// <c>sprk_policy</c> id of DK-SETTINGS: the version-5 UUID of <c>docketing-settings-policy</c> in <c>ReleaseManifestRow.RowIdNamespace</c>
    /// (pinned by the tests, which recompute it).
    /// </summary>
    internal static readonly Guid PolicyId = new("f9fef3b6-bc7b-55f6-a4de-15d0988ed373");

    /// <summary><c>sprk_policyversion</c> id of version 1: the version-5 UUID of <c>docketing-settings-policy-v1</c> in the same namespace.</summary>
    internal static readonly Guid VersionOneId = new("69164621-23d0-5508-a764-03766cce15ff");

    private const string Api = PolicyLiveRead.Api;
    private const string OwnerTeamLabel = "restricted-content owner team";
    private const int MemberReadLimit = 5;

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string> _defaultSettings;
    private readonly ILogger<DataverseWebApiDocketingSettingsSeeder> _logger;

    /// <inheritdoc/>
    public string ScopeName => AppConfigSeedScopes.DocketingSettings;

    /// <summary>Production constructor (named HttpClient, see AppConfigSeedModule).</summary>
    public DataverseWebApiDocketingSettingsSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiDocketingSettingsSeeder> logger)
        : this(httpClient, options, logger,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }),
              ReadEmbeddedDefaultSettings)
    {
    }

    /// <summary>Test seam: injects the credential factory and the default settings text.</summary>
    internal DataverseWebApiDocketingSettingsSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ILogger<DataverseWebApiDocketingSettingsSeeder> logger,
        Func<string, TokenCredential> credentialFactory,
        Func<string> defaultSettings)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        ArgumentNullException.ThrowIfNull(defaultSettings);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _logger = logger;
        _credentialFactory = credentialFactory;
        _defaultSettings = defaultSettings;
    }

    /// <summary>The embedded default settings text.</summary>
    internal static string ReadEmbeddedDefaultSettings()
    {
        using var stream = typeof(DataverseWebApiDocketingSettingsSeeder).Assembly.GetManifestResourceStream(DefaultSettingsResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{DefaultSettingsResourceName}' is missing (Sprk.Provisioning.ControlPlane.Core.csproj).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The problems of the default settings text, as sentences (empty = clean): a JSON object with a schemaVersion, <c>manualValuesWin</c>
    /// true (FR-17: manual values win and this cannot be turned off) and a body that fits <c>sprk_rulebody</c>. The full shape is
    /// <c>content/docketing/schema/settings.schema.json</c>, checked by the content CI; this is the part a seed must never write wrong.
    /// </summary>
    internal static IReadOnlyList<string> LintDefaultSettings(string text, out JsonNode? body)
    {
        body = null;
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            return [$"the default settings are not valid JSON ({ex.Message})"];
        }

        if (parsed is not JsonObject settings)
        {
            return ["the default settings are not a JSON object"];
        }

        var problems = new List<string>();
        if (settings["schemaVersion"] is not JsonValue version || version.GetValueKind() != JsonValueKind.String || string.IsNullOrWhiteSpace(version.GetValue<string>()))
        {
            problems.Add("schemaVersion is missing or not a non-empty string");
        }

        if (settings["manualValuesWin"] is not JsonValue manual || manual.GetValueKind() != JsonValueKind.True)
        {
            problems.Add("manualValuesWin is not true (FR-17: manual values win and this cannot be turned off)");
        }

        var compact = settings.ToJsonString(PolicyDefinition.CompactOptions);
        if (compact.Length > RuleBodyMaxLength)
        {
            problems.Add($"the settings are {compact.Length.ToString(CultureInfo.InvariantCulture)} characters, over the {RuleBodyMaxLength.ToString(CultureInfo.InvariantCulture)} of sprk_rulebody");
        }

        if (problems.Count == 0)
        {
            body = settings;
        }

        return problems;
    }

    /// <inheritdoc/>
    public async Task<AppConfigSeederResult> SeedAsync(AppConfigSeedInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetDataverseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TenantId);

        string settingsText;
        try
        {
            settingsText = _defaultSettings();
        }
        catch (InvalidOperationException ex)
        {
            return AppConfigSeederResult.Failed($"docketing settings seed FAILED: {ex.Message} Nothing was read or written.");
        }

        var problems = LintDefaultSettings(settingsText, out var body);
        if (problems.Count > 0 || body is null)
        {
            return AppConfigSeederResult.Failed(
                $"docketing settings seed FAILED: content/docketing/settings/default-settings.json failed its lint ({problems.Count} problem(s)): " +
                string.Join("; ", problems) + ". Nothing was read or written.");
        }

        if (string.IsNullOrWhiteSpace(input.RestrictedContentOwnerTeamId) || !Guid.TryParse(input.RestrictedContentOwnerTeamId, out var teamId) || teamId == Guid.Empty)
        {
            return AppConfigSeederResult.Failed(
                "docketing settings seed FAILED: InterStepState.RestrictedContentOwnerTeamId is " +
                (string.IsNullOrWhiteSpace(input.RestrictedContentOwnerTeamId) ? "missing" : $"not a GUID ('{input.RestrictedContentOwnerTeamId}')") +
                ". H7c (customer owner teams) writes it before H12b; the settings policy is owned by that team like every other policy and is never " +
                "written without it. Nothing was read or written.");
        }

        if (!Uri.TryCreate(input.TargetDataverseUrl, UriKind.Absolute, out var envUri))
        {
            return AppConfigSeederResult.Failed($"docketing settings seed FAILED: target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI.");
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(input.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "H12b docketing settings seeder token acquisition failed for env={EnvUrl}", input.TargetDataverseUrl);
            return AppConfigSeederResult.Failed($"docketing settings seed FAILED: token acquisition error: {ex.GetType().Name}: {ex.Message}");
        }

        var dataverse = new Session(_httpClient, envUri, cancellationToken);
        try
        {
            var domainOption = await HasOptionAsync(dataverse, "sprk_policy", RuleDomains.PolicyDomainColumn, RuleDomains.PolicyDomainDocketing, token).ConfigureAwait(false);
            var ruleTypeOption = await HasOptionAsync(dataverse, "sprk_policyversion", "sprk_ruletype", RuleTypeDocketingSettings, token).ConfigureAwait(false);
            if (domainOption != ruleTypeOption)
            {
                // Partial presence is a half-applied schema: never skipped, never written.
                throw new SeedFailure(
                    $"the schema of task 302 is half applied: {(domainOption ? "sprk_policy.sprk_domain has Docketing (100000002)" : "sprk_policy.sprk_domain has no Docketing option (100000002)")}, " +
                    $"{(ruleTypeOption ? "sprk_policyversion.sprk_ruletype has DocketingSettings (100000022)" : "sprk_policyversion.sprk_ruletype has no DocketingSettings option (100000022)")}. " +
                    "Apply scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 (task 302, applied by task 700) or import the SpaarkeMaster solution that carries it, then resume. Nothing was written.");
            }

            var rows = await dataverse.RowsAsync(
                $"sprk_policies?$select={PolicyLiveRead.PolicySelect}&$filter=sprk_policycode eq '{PolicyCode}' or sprk_policyid eq {PolicyId:D}", token).ConfigureAwait(false);

            if (!domainOption)
            {
                // A stamp that predates the rules-engine schema: provisioning must not break on it, so the scope is skipped (Deferred, which H12b
                // counts as success and records per scope in its evidence). A DK-SETTINGS row that already exists cannot be a Docketing row here: fail closed.
                if (rows.Count > 0)
                {
                    throw new SeedFailure(
                        $"the stamp has no Docketing options (task 302 schema not applied) but {rows.Count.ToString(CultureInfo.InvariantCulture)} sprk_policy row(s) hold the code {PolicyCode} or the id {PolicyId:D}. " +
                        "They cannot be judged and are never written; an administrator must resolve it. Nothing was written.");
                }

                _logger.LogWarning(
                    "H12b docketing settings seed SKIPPED: customer={CustomerId} the Docketing options (sprk_policy.sprk_domain 100000002, sprk_policyversion.sprk_ruletype 100000022) are not on this environment",
                    input.CustomerId);
                return AppConfigSeederResult.Deferred(
                    "docketing settings seed SKIPPED (not failed): this environment predates the rules-engine schema: sprk_policy.sprk_domain has no Docketing option (100000002) and " +
                    "sprk_policyversion.sprk_ruletype has no DocketingSettings option (100000022). Apply scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 (task 302, applied by task 700) or import the " +
                    "SpaarkeMaster solution that carries it; DK-SETTINGS is then created by the next H12b run with a new idempotency key (or by the settings service, task 418). Nothing was read beyond the metadata or written.");
            }

            await CheckOwnerTeamAsync(dataverse, teamId, token).ConfigureAwait(false);

            var outcome = await ApplyAsync(dataverse, rows, body, teamId, token).ConfigureAwait(false);
            if (outcome.Wrote)
            {
                await ReadBackAsync(dataverse, body, teamId, token).ConfigureAwait(false);
            }

            return AppConfigSeederResult.Ok(outcome.Summary);
        }
        catch (SeedFailure failure)
        {
            return AppConfigSeederResult.Failed($"docketing settings seed FAILED: {failure.Message}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return AppConfigSeederResult.Failed($"docketing settings seed FAILED: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Judges the rows found by code or id, then writes what is missing: nothing, the whole of DK-SETTINGS, or the rest of an interrupted
    /// seed (see the file header). Every refusal is thrown before the first write of its path.
    /// </summary>
    private static async Task<SeedOutcome> ApplyAsync(Session dataverse, List<Row> rows, JsonNode body, Guid teamId, string token)
    {
        if (rows.Count > 1)
        {
            throw new SeedFailure(
                $"{rows.Count.ToString(CultureInfo.InvariantCulture)} sprk_policy rows match the code {PolicyCode} or the id {PolicyId:D} " +
                $"({string.Join(", ", rows.Select(r => r.Text("sprk_policyid") ?? "(id unreadable)"))}); one is expected. An administrator must settle it. Nothing was written.");
        }

        if (rows.Count == 0)
        {
            var authoredBy = await AuthoredByAsync(dataverse, token).ConfigureAwait(false);
            await dataverse.SendAsync(HttpMethod.Post, "sprk_policies", PolicyBody(teamId), token).ConfigureAwait(false);
            await dataverse.SendAsync(HttpMethod.Post, "sprk_policyversions", VersionBody(body, teamId, authoredBy), token).ConfigureAwait(false);
            await dataverse.SendAsync(HttpMethod.Patch, $"sprk_policies({PolicyId:D})", PointerBody(), token).ConfigureAwait(false);
            return new SeedOutcome(
                true,
                $"docketing settings seed OK: {PolicyCode} created (policy {PolicyId:D}, version 1 {VersionOneId:D}, owned by the {OwnerTeamLabel} {teamId:D}), " +
                "read back equals the default settings.");
        }

        var row = rows[0];
        var rowId = row.Text("sprk_policyid") ?? "(id unreadable)";
        // RuleDomains.IsOntologyPolicy is the allowlist every reader of sprk_currentversion applies (the model 7.2 ratchet): an empty or Ontology
        // domain is never ours. Anything but Docketing is another domain's, named in the message.
        if (RuleDomains.IsOntologyPolicy(row.Element) || row.Int(RuleDomains.PolicyDomainColumn) != RuleDomains.PolicyDomainDocketing)
        {
            throw new SeedFailure(
                $"the code {PolicyCode} or the id {PolicyId:D} is held by sprk_policy row {rowId}, whose sprk_domain is " +
                $"{DomainText(row)}, not Docketing (100000002). It belongs to another rule domain and is never written; an administrator must resolve the collision. Nothing was written.");
        }

        if (row.Text("sprk_policycode") != PolicyCode)
        {
            throw new SeedFailure(
                $"sprk_policy row {rowId} has the id reserved for {PolicyCode} but the code '{row.Text("sprk_policycode") ?? "(empty)"}'. The code is the policy's identity and is never rewritten. Nothing was written.");
        }

        var pointer = row.GuidOf("_sprk_currentversion_value");
        if (pointer is not null)
        {
            return new SeedOutcome(
                false,
                $"docketing settings seed OK: {PolicyCode} already has a current version ({pointer.Value:D}) on policy {rowId}; nothing was written " +
                "(an existing tenant's settings are never overwritten; the settings service owns every later version).");
        }

        // A policy with no current version.
        if (!string.Equals(rowId, PolicyId.ToString("D"), StringComparison.OrdinalIgnoreCase) || row.Int("statecode") != 0)
        {
            throw new SeedFailure(
                $"{PolicyCode} (sprk_policy row {rowId}) has no current version and is not this seed's active row ({PolicyId:D}), so the seed cannot complete it. " +
                "An administrator must publish a version or remove the row. Nothing was written.");
        }

        var existingVersion = (await dataverse.RowsAsync(
            $"sprk_policyversions?$select={PolicyLiveRead.VersionSelect}&$filter=sprk_policyversionid eq {VersionOneId:D}", token).ConfigureAwait(false)).FirstOrDefault();
        if (existingVersion is not null && existingVersion.GuidOf("_sprk_policy_value") != PolicyId)
        {
            throw new SeedFailure(
                $"version row {VersionOneId:D} exists but belongs to another policy ({existingVersion.GuidOf("_sprk_policy_value")?.ToString("D") ?? "unreadable"}). Nothing was written.");
        }

        var createdVersion = existingVersion is null;
        if (createdVersion)
        {
            var authoredBy = await AuthoredByAsync(dataverse, token).ConfigureAwait(false);
            await dataverse.SendAsync(HttpMethod.Post, "sprk_policyversions", VersionBody(body, teamId, authoredBy), token).ConfigureAwait(false);
        }

        await dataverse.SendAsync(HttpMethod.Patch, $"sprk_policies({PolicyId:D})", PointerBody(), token).ConfigureAwait(false);
        return new SeedOutcome(
            true,
            $"docketing settings seed OK: completed an interrupted seed of {PolicyCode} (policy {PolicyId:D} existed with no current version; " +
            (createdVersion ? "version 1 created, " : "version 1 already existed, ") + "current version set), read back equals the default settings.");
    }

    /// <summary>
    /// Reads the policy and version 1 back. Only a row this run wrote is judged: the policy's code, domain, enabled flag, pointer and
    /// owner; the version's policy, number, rule type, owner and a rule body equal to the default settings.
    /// </summary>
    private static async Task ReadBackAsync(Session dataverse, JsonNode body, Guid teamId, string token)
    {
        var diffs = new List<string>();
        var policy = (await dataverse.RowsAsync($"sprk_policies?$select={PolicyLiveRead.PolicySelect}&$filter=sprk_policyid eq {PolicyId:D}", token).ConfigureAwait(false)).FirstOrDefault();
        if (policy is null)
        {
            diffs.Add($"policy {PolicyId:D} is absent");
        }
        else
        {
            Compare(diffs, "sprk_policycode", policy.Text("sprk_policycode"), PolicyCode);
            Compare(diffs, RuleDomains.PolicyDomainColumn, policy.Int(RuleDomains.PolicyDomainColumn), RuleDomains.PolicyDomainDocketing);
            Compare(diffs, "sprk_enabled", policy.Bool("sprk_enabled"), true);
            Compare(diffs, "sprk_currentversion", policy.GuidOf("_sprk_currentversion_value"), VersionOneId);
            Compare(diffs, "ownerid", policy.GuidOf("_ownerid_value"), teamId);
        }

        var version = (await dataverse.RowsAsync($"sprk_policyversions?$select={PolicyLiveRead.VersionSelect}&$filter=sprk_policyversionid eq {VersionOneId:D}", token).ConfigureAwait(false)).FirstOrDefault();
        if (version is null)
        {
            diffs.Add($"version {VersionOneId:D} is absent");
        }
        else
        {
            Compare(diffs, "version sprk_policy", version.GuidOf("_sprk_policy_value"), PolicyId);
            Compare(diffs, "version sprk_versionnumber", version.Int("sprk_versionnumber"), 1);
            Compare(diffs, "version sprk_ruletype", version.Int("sprk_ruletype"), RuleTypeDocketingSettings);
            Compare(diffs, "version ownerid", version.GuidOf("_ownerid_value"), teamId);
            if (!BodyEquals(version.Text("sprk_rulebody"), body))
            {
                diffs.Add("version sprk_rulebody differs from the default settings");
            }
        }

        if (diffs.Count > 0)
        {
            throw new SeedFailure(
                $"{PolicyCode} was written but the read-back does not match: {string.Join("; ", diffs)}. A resume completes or re-judges it; an existing current version is never rewritten.");
        }
    }

    private static void Compare<T>(List<string> diffs, string name, T? live, T expected)
    {
        if (!EqualityComparer<T?>.Default.Equals(live, expected))
        {
            diffs.Add($"{name} live='{live?.ToString() ?? "(empty)"}' expected='{expected}'");
        }
    }

    private static bool BodyEquals(string? liveText, JsonNode expected)
    {
        if (string.IsNullOrWhiteSpace(liveText))
        {
            return false;
        }

        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(liveText), expected);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string DomainText(Row row)
        => row.Int(RuleDomains.PolicyDomainColumn) is { } domain
            ? domain.ToString(CultureInfo.InvariantCulture) + (domain == RuleDomains.PolicyDomainBilling ? " (Billing)" : domain == RuleDomains.PolicyDomainOntology ? " (Ontology)" : string.Empty)
            : "empty (reads as Ontology) or unreadable";

    private static Dictionary<string, object?> PolicyBody(Guid teamId) => new(StringComparer.Ordinal)
    {
        ["sprk_policyid"] = PolicyId.ToString("D"),
        ["sprk_name"] = PolicyName,
        ["sprk_policycode"] = PolicyCode,
        [RuleDomains.PolicyDomainColumn] = RuleDomains.PolicyDomainDocketing,
        ["sprk_enabled"] = true,
        ["ownerid@odata.bind"] = $"/teams({teamId:D})",
    };

    private static Dictionary<string, object?> VersionBody(JsonNode body, Guid teamId, Guid authoredBy) => new(StringComparer.Ordinal)
    {
        ["sprk_policyversionid"] = VersionOneId.ToString("D"),
        ["sprk_name"] = $"{PolicyCode} v1",
        ["sprk_Policy@odata.bind"] = $"/sprk_policies({PolicyId:D})",
        ["sprk_versionnumber"] = 1,
        ["sprk_ruletype"] = RuleTypeDocketingSettings,
        ["sprk_rulebody"] = body.ToJsonString(PolicyDefinition.CompactOptions),
        ["sprk_inforcefrom"] = VersionOneInForceFrom,
        ["sprk_AuthoredBy@odata.bind"] = $"/systemusers({authoredBy:D})",
        ["ownerid@odata.bind"] = $"/teams({teamId:D})",
    };

    private static Dictionary<string, object?> PointerBody() => new(StringComparer.Ordinal)
    {
        ["sprk_CurrentVersion@odata.bind"] = $"/sprk_policyversions({VersionOneId:D})",
    };

    private static async Task<Guid> AuthoredByAsync(Session dataverse, string token)
    {
        var who = await dataverse.GetAsync("WhoAmI", token).ConfigureAwait(false);
        if (!who.TryGetProperty("UserId", out var userId) || !Guid.TryParse(userId.GetString(), out var parsed) || parsed == Guid.Empty)
        {
            throw new SeedFailure("GET WhoAmI did not return a UserId; the version's author cannot be set. Nothing was written.");
        }

        return parsed;
    }

    /// <summary>
    /// Whether the live option set carries <paramref name="value"/>. False means the schema script of task 302 (applied to DEV by task 700) or the solution
    /// that carries it has not reached this environment; an option set that cannot be read at all is a failure.
    /// </summary>
    private static async Task<bool> HasOptionAsync(Session dataverse, string entity, string column, int value, string token)
    {
        var metadata = await dataverse.GetAsync(PolicyLiveRead.OptionMetadataPath(entity, column), token).ConfigureAwait(false);
        var options = PolicyLiveRead.ParseOptions(metadata)
            ?? throw new SeedFailure($"the option set of {entity}.{column} could not be read (no options in the metadata response). Nothing was written.");
        return options.ContainsValue(value);
    }

    /// <summary>The owner team, re-read by id: exists, Owner team, not a default team, no member (the rule of DataverseWebApiPolicySeeder).</summary>
    private static async Task CheckOwnerTeamAsync(Session dataverse, Guid teamId, string token)
    {
        var teams = await dataverse.RowsAsync($"teams?$select=teamid,teamtype,isdefault&$filter=teamid eq {teamId:D}", token).ConfigureAwait(false);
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

        var members = await dataverse.RowsAsync($"teammemberships?$select=systemuserid&$filter=teamid eq {teamId:D}&$top={MemberReadLimit}", token).ConfigureAwait(false);
        if (members.Count > 0)
        {
            throw new SeedFailure($"the {OwnerTeamLabel} {teamId:D} has a member; a restricted-content owner team must have none. Nothing was written.");
        }
    }

    private sealed record SeedOutcome(bool Wrote, string Summary);

    /// <summary>One Dataverse environment. The caller's token is a parameter of every request, never held here.</summary>
    private sealed class Session(HttpClient httpClient, Uri envUri, CancellationToken cancellationToken)
    {
        internal async Task<JsonElement> GetAsync(string relative, string bearerToken)
        {
            var uri = new Uri(envUri, Api + relative);
            try
            {
                using var request = FixedGridConfigurationDefinition.BuildRequest(HttpMethod.Get, uri, bearerToken);
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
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

        /// <summary>A POST, or a PATCH of an existing row (<c>If-Match: *</c>: an update only, never an upsert of a row deleted since the read).</summary>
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

        internal Guid? GuidOf(string column) => Text(column) is { } text && Guid.TryParse(text, out var parsed) ? parsed : null;
    }

    /// <summary>A refusal the seed reports as <see cref="AppConfigSeederStatus.Failed"/> with this message.</summary>
    private sealed class SeedFailure(string message) : Exception(message);
}
