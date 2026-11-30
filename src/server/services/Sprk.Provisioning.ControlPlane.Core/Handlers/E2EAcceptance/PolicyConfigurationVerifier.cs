// -----------------------------------------------------------------------------
// PolicyConfigurationVerifier.cs
//
// H13 step 7f (#2300): the stamp has the ontology policies H12b seeded (sprk_policy + sprk_policyversion, from
// config/do-lane.policies.json, config/know-promotion.policies.json and config/intake-approval.policies.json) and they are
// IN SYNC with their definitions, so the nightly signal evaluator has rules to run and the Console Decide and Do lanes are not
// empty. The policies seeder's read-back as an acceptance check, read-only.
//
// RULE DOMAIN FIRST: sprk_policy is shared by the rule domains (RuleDomains). A policy row whose sprk_domain is not empty or Ontology
// (Billing, Docketing, an unknown value) is another domain's policy colliding with ours: a finding (PolicyComparison.DomainRefusal),
// and its columns are not judged. A row returned without the selected sprk_domain is unreadable like any other missing column; a JSON
// null is empty, which reads as Ontology.
//
// WHAT IS JUDGED, by the same rules as the seeder (PolicyComparison): every policy row exists and is active, its managed columns
// and its current-version pointer equal the definition; every version row exists and is active, its immutable columns equal the
// definition, and its sprk_inforceto is the expected end (open for the current version, the next version's inForceFrom for a
// superseded one).
//
// WHAT IS NOT JUDGED, on purpose: sprk_enabled (an administrator may turn a policy off; that is the owner's switch, not drift) and
// the owner (H12b never re-owns an existing row, so a foreign owner is not a defect of the seed).
//
// VERDICTS: Passed (every row IN SYNC) | Failed (a row ABSENT, INACTIVE, DRIFTING or of another rule domain, or an option label of a definition missing on the
// live column: H13 quarantines; H12b already completed in this run, so the operator applies the policies by script) | Inconclusive
// (no Dataverse URL or tenant, a token or read failure, an unreadable option set or definition, or a row returned without a column the
// compare needs: H13 fails Resumable, never a pass). Never writes.
//
// PLACEMENT (CLAUDE.md section 11): Existing: H12b's policies seeder writes and reads back, but nothing at acceptance proves the rows
// are still there; ISS-050's WorklistConfigurationVerifier does the same for the worklist row. Extension: reuses PolicyDefinition and
// PolicyComparison (the seeder's own definitions and compare, so the two cannot disagree), PolicyLiveRead (its read columns and option
// parse) and the H12b credential idiom. Cost of doing nothing: a stamp could reach Ready with no policies, so its nightly evaluator
// raises no signal and the Decide and Do lanes stay empty without anyone being told.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

namespace Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;

/// <summary>H13's ontology-policy check (#2300).</summary>
public interface IPolicyConfigurationVerifier
{
    /// <summary>Reads the policy and version rows and judges them against the embedded definitions. Never writes.</summary>
    Task<PolicyConfigurationOutcome> VerifyAsync(PolicyConfigurationRequest request, CancellationToken cancellationToken);
}

/// <summary>Inputs of the policy check.</summary>
public sealed record PolicyConfigurationRequest(string CustomerId, string RunId, string TenantId, string DataverseUrl);

/// <summary>Outcome of the policy check.</summary>
public abstract record PolicyConfigurationOutcome
{
    private PolicyConfigurationOutcome()
    {
    }

    /// <summary>Every policy and version row exists, is active and equals its definition.</summary>
    public sealed record Passed(string Summary) : PolicyConfigurationOutcome;

    /// <summary>A row is absent, inactive or differs from its definition (the problems, joined).</summary>
    public sealed record Failed(string Problem) : PolicyConfigurationOutcome;

    /// <summary>No verdict: a missing input, a token or read failure, or a row the compare cannot read.</summary>
    public sealed record Inconclusive(string Diagnostic) : PolicyConfigurationOutcome;
}

/// <summary>Production <see cref="IPolicyConfigurationVerifier"/> (Dataverse Web API, read-only).</summary>
public sealed class PolicyConfigurationVerifier : IPolicyConfigurationVerifier
{
    /// <summary>Named HttpClient for the Dataverse reads.</summary>
    public const string HttpClientName = "H13.PolicyConfigurationVerifier";

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<IReadOnlyList<PolicyDefinition>> _definitions;

    /// <summary>Production constructor: the H12b credential idiom (the L2 identity, a Dataverse app user since H10).</summary>
    public PolicyConfigurationVerifier(HttpClient httpClient, IOptions<AppConfigSeedOptions> options)
        : this(httpClient, options,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }),
              () => PolicyDefinition.Embedded)
    {
    }

    /// <summary>Test seam: injects the credential factory and the definitions.</summary>
    internal PolicyConfigurationVerifier(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        Func<string, TokenCredential> credentialFactory,
        Func<IReadOnlyList<PolicyDefinition>> definitions)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        ArgumentNullException.ThrowIfNull(definitions);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _credentialFactory = credentialFactory;
        _definitions = definitions;
    }

    /// <inheritdoc/>
    public async Task<PolicyConfigurationOutcome> VerifyAsync(PolicyConfigurationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.TenantId) || !Uri.TryCreate(request.DataverseUrl, UriKind.Absolute, out var envUri))
        {
            return new PolicyConfigurationOutcome.Inconclusive(
                $"The policy check needs the tenant id and an absolute Dataverse URL (tenantId='{request.TenantId}', dataverseUrl='{request.DataverseUrl}').");
        }

        IReadOnlyList<PolicyDefinition> definitions;
        try
        {
            definitions = _definitions();
        }
        catch (InvalidOperationException ex)
        {
            return new PolicyConfigurationOutcome.Inconclusive($"The policy definitions could not be read: {ex.Message}");
        }

        var lint = definitions.SelectMany(d => d.Problems.Select(p => $"config/{d.Source}: {p}")).ToList();
        if (lint.Count > 0)
        {
            return new PolicyConfigurationOutcome.Inconclusive(
                $"The policy definitions fail their lint ({lint.Count} problem(s)), so the rows cannot be judged: " + string.Join("; ", lint));
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(request.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PolicyConfigurationOutcome.Inconclusive($"Token acquisition for the policy check failed: {ex.GetType().Name}: {ex.Message}");
        }

        var reader = new Reader(_httpClient, envUri, token, cancellationToken);
        try
        {
            return await JudgeAsync(reader, definitions).ConfigureAwait(false);
        }
        catch (ReadFailure failure)
        {
            return new PolicyConfigurationOutcome.Inconclusive(failure.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new PolicyConfigurationOutcome.Inconclusive($"The policy read failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static async Task<PolicyConfigurationOutcome> JudgeAsync(Reader reader, IReadOnlyList<PolicyDefinition> definitions)
    {
        var maps = await ReadOptionMapsAsync(reader).ConfigureAwait(false);
        var labelProblems = MissingLabels(maps, definitions);
        if (labelProblems.Count > 0)
        {
            return new PolicyConfigurationOutcome.Failed(
                $"{labelProblems.Count} option label(s) of the definitions are not on the live columns, so no row can match them: " + string.Join("; ", labelProblems));
        }

        PolicyOptionValue option = (entity, column, label)
            => label is not null && maps[entity + "." + column].TryGetValue(label, out var value) ? value : null;

        var problems = new List<string>();
        var unreadable = new List<string>();
        var policyCount = 0;
        var versionCount = 0;

        foreach (var definition in definitions)
        {
            foreach (var policy in definition.Policies)
            {
                policyCount++;
                var policyRow = await reader.FirstRowAsync(
                    $"sprk_policies?$select={PolicyLiveRead.PolicySelect}&$filter=sprk_policyid eq {policy.PolicyId:D}").ConfigureAwait(false);
                if (policyRow is null)
                {
                    problems.Add($"policy {policy.Code} ({policy.PolicyId:D}) is ABSENT");
                }
                else
                {
                    JudgePolicy(policy, new LiveRow(policyRow.Value), option, problems, unreadable);
                }

                foreach (var version in policy.Versions)
                {
                    versionCount++;
                    var versionRow = await reader.FirstRowAsync(
                        $"sprk_policyversions?$select={PolicyLiveRead.VersionSelect}&$filter=sprk_policyversionid eq {version.VersionId:D}").ConfigureAwait(false);
                    if (versionRow is null)
                    {
                        problems.Add($"version {policy.Code} v{version.VersionNumber} ({version.VersionId:D}) is ABSENT");
                    }
                    else
                    {
                        JudgeVersion(policy, version, new LiveRow(versionRow.Value), option, problems, unreadable);
                    }
                }
            }
        }

        if (problems.Count > 0)
        {
            return new PolicyConfigurationOutcome.Failed($"{problems.Count} finding(s): " + string.Join("; ", problems));
        }

        if (unreadable.Count > 0)
        {
            return new PolicyConfigurationOutcome.Inconclusive(
                "A policy row came back without a column the comparison needs, so it cannot be judged: " + string.Join("; ", unreadable));
        }

        return new PolicyConfigurationOutcome.Passed(
            $"{policyCount} policies and {versionCount} versions IN SYNC ({string.Join(", ", definitions.Select(d => d.Kind))})");
    }

    private static void JudgePolicy(PolicyEntry policy, LiveRow row, PolicyOptionValue option, List<string> problems, List<string> unreadable)
    {
        // The rule domain first: another domain's row is never judged as ours (see the file header).
        if (!row.Has(RuleDomains.PolicyDomainColumn))
        {
            unreadable.Add($"policy {policy.Code}: {RuleDomains.PolicyDomainColumn}");
            return;
        }

        if (!RuleDomains.IsOntologyPolicy(row.Element))
        {
            problems.Add(PolicyComparison.DomainRefusal(policy, row.Element));
            return;
        }

        var snapshot = new PolicyRowSnapshot(
            row.Text("sprk_name"), row.Text("sprk_policycode"), row.Text("sprk_shortname"), row.Int("sprk_lane"), row.Int("sprk_subjecttype"),
            row.Int("sprk_worktype"), row.Int("sprk_severity"), row.Int("sprk_priority"), row.Bool("sprk_countstowardsuppression"),
            Enabled: null,   // never judged: the owner's switch
            row.GuidValue("_sprk_currentversion_value"), OwnerId: null);   // never judged: H12b does not re-own an existing row
        var stateCode = row.RequiredInt("statecode");
        if (row.Unreadable.Count > 0)
        {
            unreadable.Add($"policy {policy.Code}: {string.Join(", ", row.Unreadable)}");
            return;
        }

        var findings = PolicyComparison.PolicyDiffs(policy, snapshot, option).Select(d => d.Text).ToList();
        if (stateCode != 0)
        {
            findings.Insert(0, $"INACTIVE (statecode {stateCode?.ToString(CultureInfo.InvariantCulture)})");
        }

        if (findings.Count > 0)
        {
            problems.Add($"policy {policy.Code} ({policy.PolicyId:D}): {string.Join("; ", findings)}");
        }
    }

    private static void JudgeVersion(
        PolicyEntry policy, PolicyVersionEntry version, LiveRow row, PolicyOptionValue option, List<string> problems, List<string> unreadable)
    {
        var stateCode = row.RequiredInt("statecode");
        var snapshot = new PolicyVersionRowSnapshot(
            row.GuidValue("_sprk_policy_value"), row.Int("sprk_versionnumber"), row.Int("sprk_ruletype"), row.Text("sprk_rulebody"),
            row.Text("sprk_decisionplan"), row.Text("sprk_messagetemplate"), row.Text("sprk_shortheadline"), row.Text("sprk_proposedaction"),
            row.Text("sprk_inforceto"), stateCode, OwnerId: null);   // the owner is never judged
        if (row.Unreadable.Count > 0)
        {
            unreadable.Add($"version {policy.Code} v{version.VersionNumber}: {string.Join(", ", row.Unreadable)}");
            return;
        }

        var diffs = PolicyComparison.VersionDiffs(policy, version, snapshot, option, includeEnd: true)
            .Select(d => d == "statecode" ? $"INACTIVE (statecode {stateCode?.ToString(CultureInfo.InvariantCulture)})" : d)
            .ToList();
        if (diffs.Count > 0)
        {
            problems.Add($"version {policy.Code} v{version.VersionNumber} ({version.VersionId:D}) differs from the definition: {string.Join(", ", diffs)}");
        }
    }

    private static async Task<Dictionary<string, Dictionary<string, int>>> ReadOptionMapsAsync(Reader reader)
    {
        var maps = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (entity, column) in PolicyLiveRead.OptionColumns)
        {
            var metadata = await reader.GetAsync(PolicyLiveRead.OptionMetadataPath(entity, column)).ConfigureAwait(false);
            maps[entity + "." + column] = PolicyLiveRead.ParseOptions(metadata)
                ?? throw new ReadFailure($"The option set of {entity}.{column} could not be read (no options in the metadata response).");
        }

        return maps;
    }

    /// <summary>Every label of the definitions that its live column lacks.</summary>
    private static List<string> MissingLabels(Dictionary<string, Dictionary<string, int>> maps, IReadOnlyList<PolicyDefinition> definitions)
    {
        var problems = new List<string>();
        void Require(string where, string entity, string column, string? label)
        {
            if (label is not null && !maps[entity + "." + column].ContainsKey(label))
            {
                problems.Add($"{where}: {column} '{label}' is not on {entity}.{column} (live: {string.Join(", ", maps[entity + "." + column].Keys.Order(StringComparer.Ordinal))})");
            }
        }

        foreach (var definition in definitions)
        {
            foreach (var policy in definition.Policies)
            {
                var at = $"config/{definition.Source} {policy.Code}";
                Require(at, "sprk_policy", "sprk_lane", policy.Lane);
                Require(at, "sprk_policy", "sprk_subjecttype", policy.SubjectType);
                Require(at, "sprk_policy", "sprk_worktype", policy.WorkType);
                Require(at, "sprk_policy", "sprk_severity", policy.Severity);
                foreach (var version in policy.Versions)
                {
                    Require($"{at} v{version.VersionNumber}", "sprk_policyversion", "sprk_ruletype", version.RuleType);
                }
            }
        }

        return problems;
    }

    /// <summary>A read the check cannot complete; reported as Inconclusive.</summary>
    private sealed class ReadFailure(string message) : Exception(message);

    /// <summary>One Dataverse environment and the caller's token for the check; GET only.</summary>
    private sealed class Reader(HttpClient httpClient, Uri envUri, string bearerToken, CancellationToken cancellationToken)
    {
        internal async Task<JsonElement> GetAsync(string relative)
        {
            var uri = new Uri(envUri, PolicyLiveRead.Api + relative);
            using var request = WorklistGridConfiguration.BuildRequest(HttpMethod.Get, uri, bearerToken);
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ReadFailure($"GET {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {WorklistGridConfiguration.Truncate(text)}");
            }

            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }

        /// <summary>The first row of a collection query, or null when there is none. A response without a value array is unreadable, never "no rows".</summary>
        internal async Task<JsonElement?> FirstRowAsync(string relative)
        {
            var root = await GetAsync(relative).ConfigureAwait(false);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                throw new ReadFailure($"GET {PolicyLiveRead.Api}{relative.Split('?')[0]} returned no value array.");
            }

            return value.GetArrayLength() == 0 ? null : value[0];
        }
    }

    /// <summary>
    /// A row as read. A column the response lacks, or holds as another JSON kind, is recorded in <see cref="Unreadable"/> and reads as null:
    /// the caller then reports "no verdict" for the row instead of comparing a value that was never read. A column held as JSON null is a
    /// real null (a difference when the definition has a value).
    /// </summary>
    private sealed class LiveRow(JsonElement element)
    {
        private readonly List<string> _unreadable = [];

        internal IReadOnlyList<string> Unreadable => _unreadable;

        /// <summary>The row as read, for <see cref="RuleDomains.IsOntologyPolicy"/>.</summary>
        internal JsonElement Element => element;

        /// <summary>Whether the response carries the column at all (a JSON null counts as present).</summary>
        internal bool Has(string column) => element.TryGetProperty(column, out _);

        internal string? Text(string column)
            => Read(column, JsonValueKind.String, v => v.GetString());

        internal int? Int(string column)
            => Read(column, JsonValueKind.Number, v => v.TryGetInt32(out var number) ? number : (int?)null);

        /// <summary>A number that must be present and non-null (the state code); a null is unreadable.</summary>
        internal int? RequiredInt(string column)
        {
            var value = Int(column);
            if (value is null && !_unreadable.Contains(column))
            {
                _unreadable.Add(column);
            }

            return value;
        }

        internal bool? Bool(string column)
        {
            if (!element.TryGetProperty(column, out var v))
            {
                _unreadable.Add(column);
                return null;
            }

            switch (v.ValueKind)
            {
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return v.GetBoolean();
                case JsonValueKind.Null:
                    return null;
                default:
                    _unreadable.Add(column);
                    return null;
            }
        }

        internal Guid? GuidValue(string column)
        {
            var text = Text(column);
            if (text is null)
            {
                return null;
            }

            if (System.Guid.TryParse(text, out var id))
            {
                return id;
            }

            _unreadable.Add(column);
            return null;
        }

        private T? Read<T>(string column, JsonValueKind kind, Func<JsonElement, T?> parse)
        {
            if (!element.TryGetProperty(column, out var v))
            {
                _unreadable.Add(column);
                return default;
            }

            if (v.ValueKind == JsonValueKind.Null)
            {
                return default;
            }

            if (v.ValueKind != kind)
            {
                _unreadable.Add(column);
                return default;
            }

            var parsed = parse(v);
            if (parsed is null)
            {
                _unreadable.Add(column);
            }

            return parsed;
        }
    }
}
