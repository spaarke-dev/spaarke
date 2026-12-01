// -----------------------------------------------------------------------------
// DataverseWebApiSearchIndexCatalogSeeder.cs
//
// #2429, owner decision 2026-10-29 (B) (field-mapping-server-write-path-r1 design §13.5 question 2, §14.5): H12b scope
// "search-index-catalog". Seeds one sprk_aisearchindex row per index H2b built and verified on the stamp's own Azure AI Search
// service, so the BFF's allow-list (DataverseAllowedIndexesProvider: active rows' sprk_searchindexname) and the Semantic Search
// index picker (aiSearchIndexService.listActiveSearchIndexes, read as the user) have their catalog. Without rows the picker shows
// "No indexes configured for your role". No business unit gets sprk_ai_search_index (this seeder never touches businessunit).
//
// SOURCE: InterStepState.AiSearchIndexNames (H2b; the canonical catalog, in order) on InterStepState.AiSearchEndpoint (H2a). The
// rows and H4b's AiSearch__AllowedIndexes fallback are therefore built from the same list. Every name must be a canonical,
// non-retired index (ICanonicalIndexCatalog), and the list must hold CanonicalIndexCatalog.KnowledgeIndexName, the BFF's tenant
// default, whose row alone is sprk_isdefault. Anything else fails before any write.
//
// ROW (the columns the readers use; Entity.xml sprk_AISearchIndex):
//   sprk_searchindexname  the index name (the table's primary name; the key this seeder finds rows by)
//   sprk_displayname      derived from the name: "spaarke-" and "-index" dropped, words capitalised ("spaarke-files-index" -> "Files")
//   sprk_endpoint         the stamp's search endpoint, scheme + host (no path)
//   sprk_targetentitytype All (100000000): the picker then searches the index tenant-wide, trimmed row by row by the BFF
//   sprk_displayorder     10, 20, ... in the list's order
//   sprk_isdefault        true only on the knowledge index row
//   ownerid               the Customer Configuration Owners team (FR-39), bound ON THE CREATE
//
// RULES (FR-39, design §13.3a; the same rules as the field-mapping scope):
//   - A missing or non-GUID InterStepState.CustomerConfigurationOwnerTeamId fails the scope closed: nothing read or written. The
//     seeder never resolves the team itself (H7c verified it).
//   - JUDGE BEFORE WRITE: every name's rows are read and judged first; then the missing rows are POSTed; then each created row is
//     read back (owner = the team, managed columns as written). A difference fails the scope.
//   - An existing row is never written: a managed column that differs (an administrator's change, an inactive row, a second row of
//     the same name) is reported as drift, and a row owned by anyone else is named, not re-owned (the reference-data scope's
//     "create-if-missing, drift reported, never overwritten", ISS-039; the policies scope's "never re-owned"). There is no PATCH.
//   - The bearer token is a parameter of every request; nothing holds it.
//
// WHY A NEW SEEDER (CLAUDE.md section 11):
//   - Existing: H12b's seeders each own one table family; none writes sprk_aisearchindex. H2b creates the Azure AI Search indexes,
//     not Dataverse rows; H4b writes the allow-list setting only.
//   - Extension: a new IAppConfigSeeder on the existing scope seam (options, credential idiom, request helpers reused).
//   - Cost of doing nothing: on every customer stamp the Semantic Search picker shows no index and users cannot choose among the
//     seven (the owner's reason for decision (B)).
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AiSearchIndex;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>H12b <see cref="IAppConfigSeeder"/> for the <c>sprk_aisearchindex</c> catalog (#2429, owner decision 2026-10-29 (B)).</summary>
public sealed class DataverseWebApiSearchIndexCatalogSeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls.</summary>
    public const string HttpClientName = "H12b.DataverseWebApiSearchIndexCatalogSeeder";

    /// <summary><c>sprk_aisearchindex.sprk_targetentitytype</c> "All" (100000000): the picker's tenant-wide scope.</summary>
    internal const int TargetEntityTypeAll = 100000000;

    /// <summary>The <c>sprk_displayorder</c> step between rows (10, 20, ...).</summary>
    internal const int DisplayOrderStep = 10;

    /// <summary><c>sprk_endpoint</c> is nvarchar(100).</summary>
    private const int EndpointMaxLength = 100;

    private const string Api = "/api/data/v9.2/";
    private const string EntitySet = "sprk_aisearchindexes";
    private const string OwnerTeamLabel = "Customer Configuration Owners team";

    private const string RowSelect =
        "sprk_aisearchindexid,sprk_searchindexname,sprk_displayname,sprk_endpoint,sprk_targetentitytype,sprk_displayorder,sprk_isdefault,statecode,_ownerid_value";

    private readonly HttpClient _httpClient;
    private readonly ICanonicalIndexCatalog _catalog;
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly ILogger<DataverseWebApiSearchIndexCatalogSeeder> _logger;

    /// <inheritdoc/>
    public string ScopeName => AppConfigSeedScopes.SearchIndexCatalog;

    /// <summary>Production constructor (named HttpClient, see AppConfigSeedModule).</summary>
    public DataverseWebApiSearchIndexCatalogSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ICanonicalIndexCatalog catalog,
        ILogger<DataverseWebApiSearchIndexCatalogSeeder> logger)
        : this(httpClient, options, catalog, logger,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam: injects the credential factory.</summary>
    internal DataverseWebApiSearchIndexCatalogSeeder(
        HttpClient httpClient,
        IOptions<AppConfigSeedOptions> options,
        ICanonicalIndexCatalog catalog,
        ILogger<DataverseWebApiSearchIndexCatalogSeeder> logger,
        Func<string, TokenCredential> credentialFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        _httpClient = httpClient;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
        _catalog = catalog;
        _logger = logger;
        _credentialFactory = credentialFactory;
    }

    /// <summary>
    /// The display name of an index's row: <c>spaarke-</c> and <c>-index</c> dropped, each remaining word capitalised
    /// (<c>spaarke-session-files</c> -> <c>Session Files</c>).
    /// </summary>
    internal static string DisplayNameOf(string indexName)
    {
        var core = indexName.StartsWith("spaarke-", StringComparison.Ordinal) ? indexName["spaarke-".Length..] : indexName;
        core = core.EndsWith("-index", StringComparison.Ordinal) ? core[..^"-index".Length] : core;
        return string.Join(' ', core.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
    }

    /// <inheritdoc/>
    public async Task<AppConfigSeederResult> SeedAsync(AppConfigSeedInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetDataverseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TenantId);

        // FR-39: the rows are owned by H7c's team and are never written without it (fail closed, before any read or write).
        if (string.IsNullOrWhiteSpace(input.CustomerConfigurationOwnerTeamId)
            || !Guid.TryParse(input.CustomerConfigurationOwnerTeamId, out var teamId) || teamId == Guid.Empty)
        {
            return AppConfigSeederResult.Failed(
                "search-index catalog seed FAILED: InterStepState.CustomerConfigurationOwnerTeamId is " +
                (string.IsNullOrWhiteSpace(input.CustomerConfigurationOwnerTeamId)
                    ? "missing"
                    : $"not a GUID ('{input.CustomerConfigurationOwnerTeamId}')") +
                ". H7c (customer owner teams) writes it before H12b; the catalog rows are owned by that team (FR-39) and are never " +
                "written without it. Nothing was read or written.");
        }

        if (PlanProblem(input.AiSearchIndexNames) is { } namesProblem)
        {
            return AppConfigSeederResult.Failed($"search-index catalog seed FAILED: {namesProblem} Nothing was read or written.");
        }

        if (EndpointOf(input.AiSearchEndpoint) is not { } endpoint)
        {
            return AppConfigSeederResult.Failed(
                $"search-index catalog seed FAILED: InterStepState.AiSearchEndpoint ('{input.AiSearchEndpoint ?? "(missing)"}') is not an " +
                $"absolute https URL of at most {EndpointMaxLength} characters. H2a records the stamp's search endpoint before H2b; " +
                "re-run H2a if it is missing. Nothing was read or written.");
        }

        if (!Uri.TryCreate(input.TargetDataverseUrl, UriKind.Absolute, out var envUri))
        {
            return AppConfigSeederResult.Failed(
                $"search-index catalog seed FAILED: target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI.");
        }

        string token;
        try
        {
            var scope = new Uri(envUri, "/").ToString().TrimEnd('/') + "/.default";
            token = (await _credentialFactory(input.TenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "H12b search-index catalog seeder token acquisition failed for env={EnvUrl}", input.TargetDataverseUrl);
            return AppConfigSeederResult.Failed($"search-index catalog seed FAILED: token acquisition error: {ex.GetType().Name}: {ex.Message}");
        }

        var expected = input.AiSearchIndexNames!
            .Select((name, index) => new CatalogRow(
                name, DisplayNameOf(name), endpoint, TargetEntityTypeAll, (index + 1) * DisplayOrderStep,
                string.Equals(name, CanonicalIndexCatalog.KnowledgeIndexName, StringComparison.Ordinal)))
            .ToList();

        try
        {
            // ---- read and judge every name: no write until all are judged ----
            var missing = new List<CatalogRow>();
            var drift = new List<string>();
            var foreignOwned = new List<string>();
            var unchanged = 0;
            foreach (var row in expected)
            {
                var live = await RowsNamedAsync(envUri, row.Name, token, cancellationToken).ConfigureAwait(false);
                if (live.Count == 0)
                {
                    missing.Add(row);
                    continue;
                }

                if (live.Count > 1)
                {
                    drift.Add($"{row.Name}: {live.Count} rows have this name (one expected)");
                }

                var rowDrift = new List<string>();
                foreach (var existing in live)
                {
                    rowDrift.AddRange(Differences(row, existing));
                    if (!IsOwnedBy(existing, teamId))
                    {
                        foreignOwned.Add($"{row.Name} ({Text(existing, "sprk_aisearchindexid") ?? "id unreadable"}) owned by '{Text(existing, "_ownerid_value") ?? "(unreadable)"}'");
                    }
                }

                if (rowDrift.Count > 0)
                {
                    drift.Add($"{row.Name}: {string.Join(", ", rowDrift)}");
                    _logger.LogWarning(
                        "H12b search-index catalog drift (report only, row NOT overwritten): customer={CustomerId} index={Index} {Drift}",
                        input.CustomerId, row.Name, string.Join(", ", rowDrift));
                }
                else if (live.Count == 1)
                {
                    unchanged++;
                }
            }

            // ---- write: the missing rows, each owned on the create ----
            foreach (var row in missing)
            {
                await SendAsync(HttpMethod.Post, "sprk_aisearchindexes", envUri, IndexRowCreateBody(row, teamId), token, cancellationToken).ConfigureAwait(false);
            }

            // ---- read back every row this run created ----
            var readBackProblems = new List<string>();
            foreach (var row in missing)
            {
                var live = await RowsNamedAsync(envUri, row.Name, token, cancellationToken).ConfigureAwait(false);
                if (live.Count != 1)
                {
                    readBackProblems.Add($"{row.Name}: {live.Count} rows after the create (one expected)");
                    continue;
                }

                var problems = Differences(row, live[0]).ToList();
                if (!IsOwnedBy(live[0], teamId))
                {
                    problems.Add($"ownerid live='{Text(live[0], "_ownerid_value") ?? "(unreadable)"}' expected='{teamId:D}' (the {OwnerTeamLabel})");
                }

                if (problems.Count > 0)
                {
                    readBackProblems.Add($"{row.Name}: {string.Join(", ", problems)}");
                }
            }

            if (readBackProblems.Count > 0)
            {
                return AppConfigSeederResult.Failed(
                    $"search-index catalog seed FAILED: rows were created but the read-back differs (FR-39): {string.Join("; ", readBackProblems)}. " +
                    "The seeder does not retry under another owner: check that the team holds the Customer Configuration Owner role (H7c), " +
                    "then resume.");
            }

            var text =
                $"search-index catalog seed OK: {expected.Count} index row(s) on {endpoint}: {missing.Count} created (owned by the " +
                $"{OwnerTeamLabel} {teamId:D}, read back), {unchanged} unchanged; default '{CanonicalIndexCatalog.KnowledgeIndexName}'.";
            if (drift.Count > 0)
            {
                text += $" {drift.Count} index(es) DRIFTED from the seed and were left unchanged (report only): {string.Join("; ", drift)}.";
            }

            if (foreignOwned.Count > 0)
            {
                text += $" {foreignOwned.Count} existing row(s) are owned by someone other than the {OwnerTeamLabel} and were NOT re-owned " +
                    $"(report only; re-owning live rows needs the owner's go): {string.Join("; ", foreignOwned)}.";
            }

            return AppConfigSeederResult.Ok(text);
        }
        catch (SeedFailure failure)
        {
            return AppConfigSeederResult.Failed($"search-index catalog seed FAILED: {failure.Message}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return AppConfigSeederResult.Failed($"search-index catalog seed FAILED: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Why the index list cannot be seeded, or null: it must be present, free of duplicates, hold only canonical non-retired names and
    /// hold the knowledge index (the one default).
    /// </summary>
    private string? PlanProblem(IReadOnlyList<string>? names)
    {
        if (names is null || names.Count == 0)
        {
            return "InterStepState.AiSearchIndexNames is missing or empty. H2b records the indexes it verified before H12b; re-run H2b.";
        }

        var duplicates = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            return $"InterStepState.AiSearchIndexNames names an index more than once ({string.Join(", ", duplicates)}).";
        }

        var unknown = names.Where(n => !_catalog.CanonicalIndexNames.Contains(n, StringComparer.Ordinal) || _catalog.IsRetired(n)).ToList();
        if (unknown.Count > 0)
        {
            return $"InterStepState.AiSearchIndexNames holds index name(s) outside the canonical catalog ({string.Join(", ", unknown)}).";
        }

        return names.Contains(CanonicalIndexCatalog.KnowledgeIndexName, StringComparer.Ordinal)
            ? null
            : $"InterStepState.AiSearchIndexNames lacks the knowledge index '{CanonicalIndexCatalog.KnowledgeIndexName}', whose row is the default.";
    }

    /// <summary>The endpoint as a row stores it (scheme + host), or null when it is not an absolute https URL that fits the column.</summary>
    private static string? EndpointOf(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        var endpoint = uri.GetLeftPart(UriPartial.Authority);
        return endpoint.Length <= EndpointMaxLength ? endpoint : null;
    }

    /// <summary>Every managed column of a live row that differs from the seed (empty when it matches).</summary>
    private static IEnumerable<string> Differences(CatalogRow expected, JsonElement live)
    {
        if (!string.Equals(Text(live, "sprk_displayname"), expected.DisplayName, StringComparison.Ordinal))
        {
            yield return $"sprk_displayname live='{Text(live, "sprk_displayname")}' seed='{expected.DisplayName}'";
        }

        if (!string.Equals(Text(live, "sprk_endpoint")?.Trim().TrimEnd('/'), expected.Endpoint, StringComparison.OrdinalIgnoreCase))
        {
            yield return $"sprk_endpoint live='{Text(live, "sprk_endpoint")}' seed='{expected.Endpoint}'";
        }

        if (Int(live, "sprk_targetentitytype") != expected.TargetEntityType)
        {
            yield return $"sprk_targetentitytype live='{Int(live, "sprk_targetentitytype")?.ToString(CultureInfo.InvariantCulture)}' seed='{expected.TargetEntityType}'";
        }

        if (Int(live, "sprk_displayorder") != expected.DisplayOrder)
        {
            yield return $"sprk_displayorder live='{Int(live, "sprk_displayorder")?.ToString(CultureInfo.InvariantCulture)}' seed='{expected.DisplayOrder}'";
        }

        if (Bool(live, "sprk_isdefault") != expected.IsDefault)
        {
            yield return $"sprk_isdefault live='{Bool(live, "sprk_isdefault")}' seed='{expected.IsDefault}'";
        }

        if (Int(live, "statecode") != 0)
        {
            yield return $"statecode live='{Int(live, "statecode")?.ToString(CultureInfo.InvariantCulture)}' seed='0' (inactive: the allow-list and the picker skip it)";
        }
    }

    /// <summary>A new catalog row, owned on the create by the Customer Configuration Owners team (FR-39).</summary>
    private static Dictionary<string, object?> IndexRowCreateBody(CatalogRow row, Guid teamId) => new(StringComparer.Ordinal)
    {
        ["sprk_searchindexname"] = row.Name,
        ["sprk_displayname"] = row.DisplayName,
        ["sprk_endpoint"] = row.Endpoint,
        ["sprk_targetentitytype"] = row.TargetEntityType,
        ["sprk_displayorder"] = row.DisplayOrder,
        ["sprk_isdefault"] = row.IsDefault,
        ["ownerid@odata.bind"] = $"/teams({teamId:D})",
    };

    private static bool IsOwnedBy(JsonElement row, Guid teamId)
        => Guid.TryParse(Text(row, "_ownerid_value"), out var owner) && owner == teamId;

    /// <summary>The rows whose primary name is <paramref name="indexName"/>. A response without a value array is unreadable, never "no rows".</summary>
    private async Task<List<JsonElement>> RowsNamedAsync(Uri envUri, string indexName, string bearerToken, CancellationToken cancellationToken)
    {
        var filter = $"sprk_searchindexname eq '{indexName.Replace("'", "''", StringComparison.Ordinal)}'";
        var uri = new Uri(envUri, $"{Api}{EntitySet}?$select={RowSelect}&$filter={Uri.EscapeDataString(filter)}");
        using var request = WorklistGridConfiguration.BuildRequest(HttpMethod.Get, uri, bearerToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new SeedFailure($"GET {uri.AbsolutePath} ({indexName}) returned {(int)response.StatusCode} {response.StatusCode}. Body: {WorklistGridConfiguration.Truncate(text)}");
        }

        using var document = JsonDocument.Parse(text);
        if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw new SeedFailure($"GET {uri.AbsolutePath} ({indexName}) returned no value array.");
        }

        return value.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    /// <summary>A create. There is no PATCH in this seeder: an existing row is never written.</summary>
    private async Task SendAsync(HttpMethod method, string entitySet, Uri envUri, IDictionary<string, object?> body, string bearerToken, CancellationToken cancellationToken)
    {
        var uri = new Uri(envUri, Api + entitySet);
        using var request = WorklistGridConfiguration.BuildRequest(method, uri, bearerToken);
        request.Content = JsonContent.Create(body);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new SeedFailure($"{method} {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {WorklistGridConfiguration.Truncate(text)}");
        }
    }

    private static string? Text(JsonElement row, string column)
        => row.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement row, string column)
        => row.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static bool? Bool(JsonElement row, string column)
        => row.TryGetProperty(column, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    /// <summary>One catalog row as the seed writes it.</summary>
    private sealed record CatalogRow(string Name, string DisplayName, string Endpoint, int TargetEntityType, int DisplayOrder, bool IsDefault);

    /// <summary>A refusal the seed reports as <see cref="AppConfigSeederStatus.Failed"/> with this message.</summary>
    private sealed class SeedFailure(string message) : Exception(message);
}
