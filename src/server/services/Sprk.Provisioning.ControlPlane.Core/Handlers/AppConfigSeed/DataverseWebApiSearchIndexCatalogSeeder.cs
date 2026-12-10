// -----------------------------------------------------------------------------
// DataverseWebApiSearchIndexCatalogSeeder.cs
//
// #3515 (split from #2429; owner decision 2026-10-29 (B), field-mapping-server-write-path-r1 design §13.5 question 2, §14.5): H12b
// scope "search-index-catalog". Seeds the sprk_aisearchindex rows the Semantic Search page's index picker lists. Without rows the
// picker shows "No indexes configured for your role" on every customer stamp. No business unit gets sprk_ai_search_index (this
// seeder never touches businessunit).
//
// THE FIVE ROWS (SeedRows; the shape of the working rows on the dev environment). The picker routes a row by the LABEL of its
// sprk_targetentitytype (src/client/code-pages/SemanticSearch/src/services/targetEntityNormalize.ts and App.tsx): "Document" runs
// a document search on that index (keeping the host record's scope), "Matter" / "Project" / "Invoice" run a record search
// (/api/ai/search/records) on that index, "All" a tenant-wide document search. A document search works only on a files-shaped
// index, so each files-shaped index (files; discovery, the same schema with 1024-token chunks) gets one Document row and the
// records index one row per record type it holds:
//   spaarke-files-index      Files      Document (100000004)  10  the default (sprk_isdefault), see below
//   spaarke-records-index    Matters    Matter   (100000001)  20
//   spaarke-records-index    Projects   Project  (100000002)  30
//   spaarke-records-index    Invoices   Invoice  (100000003)  40
//   spaarke-discovery-index  Discovery  Document (100000004)  50  ISS-071: dev's active "Discovery Tier" row
// Dev's other picker row the parity audit named, spaarke-knowledge-index-v2, is NOT seeded: the index is retired
// (CanonicalIndexCatalog.RetiredIndexNames), H2b never builds it, and dev's row for it is inactive.
// Each row also carries sprk_endpoint = the stamp's search endpoint (InterStepState.AiSearchEndpoint, H2a; scheme + host). The
// option values are pinned to Entity.xml (optionset sprk_aisearchindex_sprk_targetentitytype) by the ArchTest
// SearchIndexCatalogSeedParityTests, which also pins each name to a canonical, non-retired index.
//
// RELEASE ORDER: the BFF's allow-list (DataverseAllowedIndexesProvider) must be the UNION of AiSearch:AllowedIndexes and the
// active rows (#3515 Part A) on a stamp's BFF before this scope seeds that stamp. A BFF from before the union takes the rows AS the
// allow-list once any exists, so these rows would narrow it to the files and records indexes and every other index would be
// refused (400 INDEX_NOT_ALLOWED).
//
// RULES (FR-39, design §13.3a; the same rules as the field-mapping scope):
//   - PRECONDITIONS, checked before anything is read or written: InterStepState.CustomerConfigurationOwnerTeamId is a GUID (H7c);
//     the search endpoint is an absolute https URL that fits the column (H2a); both seeded index names are in
//     InterStepState.AiSearchIndexNames (the indexes H2b built and verified; H12b <- H11 <- H7 <- H9 <- H4b <- H2b) and are
//     canonical, non-retired names (ICanonicalIndexCatalog). Any miss fails the scope closed.
//   - KEY = (sprk_searchindexname, sprk_targetentitytype). The table's rows (active and inactive) are read once and all five keys
//     are judged before any write. A key with a row is never written: a managed column that differs, an inactive row or a second
//     row for the key is reported as drift and left unchanged (the administrator's values win). Only missing keys are created.
//   - RE-OWN (design §13.3a "an existing row whose owner is not the team is reassigned to it"; owner decision 2026-12-01): every
//     row matched by a seeded key and owned by anyone but the team is re-owned to it, before any create: a conditional PATCH
//     (If-Match: *, so a row deleted since the read is never re-created) whose body is the owner bind alone (ReownBody), so no
//     other column is written, then the owner read back. A row with no readable id, a refused PATCH or another owner after it
//     fails the scope; nothing is deleted (the row is not this run's) and a resume re-owns it again. Rows of other keys (an
//     administrator's own picker rows) are never touched.
//   - DEFAULT: the files row is created with sprk_isdefault=true unless an active row other than the files key is already the
//     default; then it is created with sprk_isdefault=false and the diagnostic says so (never two defaults; the administrator's
//     row is never touched).
//   - OWNER: each created row is owned on the create (ownerid@odata.bind -> the Customer Configuration Owners team), never
//     create-then-assign, and read back (owner and managed columns). A read-back that does not verify the row (an owner that is
//     not the team, a managed column that differs, a missing row, a GET that fails or throws) deletes every row this run created
//     (newest first; a 404 counts as removed) and fails the scope, so a resume re-creates them under the team; when a delete
//     fails, the failure names the rows left, which an operator must delete or re-own before resuming.
//     Known limit: a cancellation of the run (its token) propagates without deleting; a row created just before it is
//     unverified, and a resume finds it as an existing row (its columns are judged and reported, its owner re-owned if needed).
//   - The bearer token is a parameter of every request; nothing holds it.
//
// WHY A NEW SEEDER (CLAUDE.md section 11):
//   - Existing: H12b's seeders each own one table family; none writes sprk_aisearchindex. H2b creates the Azure AI Search indexes,
//     not Dataverse rows; H4b writes the allow-list setting only.
//   - Extension: a new IAppConfigSeeder on the existing scope seam (options, credential idiom, request helpers reused); the
//     field-mapping seeder's owner rules are copied, not shared, because its find-by-name flow does not fit a judged table.
//   - Cost of doing nothing: on every customer stamp the Semantic Search picker shows no index, so users cannot search documents
//     or matters, projects and invoices from that page (the owner's reason for decision (B)).
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AiSearchIndex;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>H12b <see cref="IAppConfigSeeder"/> for the <c>sprk_aisearchindex</c> picker catalog (#3515).</summary>
public sealed class DataverseWebApiSearchIndexCatalogSeeder : IAppConfigSeeder
{
    /// <summary>Named HttpClient for outbound Dataverse Web API calls.</summary>
    public const string HttpClientName = "H12b.DataverseWebApiSearchIndexCatalogSeeder";

    /// <summary>The files index: its row is the picker's document search and the default candidate.</summary>
    internal const string FilesIndexName = "spaarke-files-index";

    /// <summary>The records index: one row per record type it holds (record search).</summary>
    internal const string RecordsIndexName = "spaarke-records-index";

    /// <summary>
    /// The rows this scope maintains, in display order. The target entity type is the option value of
    /// <c>sprk_aisearchindex_sprk_targetentitytype</c> (Entity.xml; pinned by <c>SearchIndexCatalogSeedParityTests</c>): Document
    /// 100000004, Matter 100000001, Project 100000002, Invoice 100000003. Kept as literals so that test can read them from source.
    /// </summary>
    internal static readonly IReadOnlyList<CatalogSeedRow> SeedRows =
    [
        new("spaarke-files-index", "Files", 100000004, 10, IsDefaultCandidate: true),
        new("spaarke-records-index", "Matters", 100000001, 20, IsDefaultCandidate: false),
        new("spaarke-records-index", "Projects", 100000002, 30, IsDefaultCandidate: false),
        new("spaarke-records-index", "Invoices", 100000003, 40, IsDefaultCandidate: false),
        new("spaarke-discovery-index", "Discovery", 100000004, 50, IsDefaultCandidate: false),
    ];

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

        if (IndexNamesProblem(input.AiSearchIndexNames) is { } namesProblem)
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
                $"search-index catalog seed FAILED: target Dataverse URL '{input.TargetDataverseUrl}' is not a valid absolute URI. " +
                "Nothing was read or written.");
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

        var run = new SeedRun();
        try
        {
            // ---- read the table once (active and inactive rows) and judge every key: no write until all are judged ----
            var live = await AllRowsAsync(envUri, token, cancellationToken).ConfigureAwait(false);

            var otherDefaults = live
                .Where(row => Int(row, "statecode") == 0 && Bool(row, "sprk_isdefault") == true && !IsKeyOf(row, SeedRows.Single(s => s.IsDefaultCandidate)))
                .Select(Describe)
                .ToList();
            var expected = SeedRows
                .Select(seed => new CatalogRow(seed, endpoint, seed.IsDefaultCandidate && otherDefaults.Count == 0))
                .ToList();

            var missing = new List<CatalogRow>();
            var drift = new List<string>();
            var foreignOwned = new List<(Guid Id, string? Owner, string Label)>();
            var unchanged = 0;
            foreach (var row in expected)
            {
                var matched = live.Where(r => IsKeyOf(r, row.Seed)).ToList();
                if (matched.Count == 0)
                {
                    missing.Add(row);
                    continue;
                }

                var rowDrift = new List<string>();
                if (matched.Count > 1)
                {
                    rowDrift.Add($"{matched.Count} rows have this key (one expected)");
                }

                foreach (var existing in matched)
                {
                    rowDrift.AddRange(Differences(row, existing).Select(d => $"{Text(existing, "sprk_aisearchindexid") ?? "(id unreadable)"} {d}"));
                    if (!IsOwnedBy(existing, teamId))
                    {
                        var idText = Text(existing, "sprk_aisearchindexid");
                        if (!Guid.TryParse(idText, out var existingId) || existingId == Guid.Empty)
                        {
                            throw new SeedFailure(
                                $"an existing {row.Seed.Label} row owned by '{Text(existing, "_ownerid_value") ?? "(unreadable)"}' has no readable " +
                                $"sprk_aisearchindexid ('{idText ?? "(none)"}'), so it cannot be re-owned. Nothing was written.");
                        }

                        foreignOwned.Add((existingId, Text(existing, "_ownerid_value"), row.Seed.Label));
                    }
                }

                if (rowDrift.Count > 0)
                {
                    drift.Add($"{row.Seed.Label}: {string.Join(", ", rowDrift)}");
                    _logger.LogWarning(
                        "H12b search-index catalog drift (report only, row NOT overwritten): customer={CustomerId} key={Key} {Drift}",
                        input.CustomerId, row.Seed.Label, string.Join(", ", rowDrift));
                }
                else
                {
                    unchanged++;
                }
            }

            // ---- re-own: every matched row owned by anyone but the team, owner only, read back (before any create) ----
            foreach (var (existingId, owner, label) in foreignOwned)
            {
                await ReownAsync(envUri, token, existingId, owner, label, teamId, run, cancellationToken).ConfigureAwait(false);
            }

            // ---- write: the missing keys, each owned on the create and read back before the next ----
            foreach (var row in missing)
            {
                if (await CreateAndReadBackAsync(envUri, token, row, teamId, run, cancellationToken).ConfigureAwait(false) is { } failure)
                {
                    return failure;
                }
            }

            var filesRow = expected.Single(r => r.Seed.IsDefaultCandidate);
            var text =
                $"search-index catalog seed OK: {expected.Count} picker row(s) on {endpoint}: {missing.Count} created (owned by the " +
                $"{OwnerTeamLabel} {teamId:D}, read back), {unchanged} unchanged.";
            if (otherDefaults.Count == 0)
            {
                text += $" Default: {filesRow.Seed.Label}.";
            }
            else
            {
                text += $" Another active row is already the default ({string.Join("; ", otherDefaults)}), so the {filesRow.Seed.Label} row is " +
                    (missing.Contains(filesRow) ? "created" : "expected") + " with sprk_isdefault=false and that row is left unchanged.";
            }

            if (drift.Count > 0)
            {
                text += $" {drift.Count} key(s) DRIFTED from the seed and were left unchanged (report only): {string.Join("; ", drift)}.";
            }

            if (run.Reowned.Count > 0)
            {
                text += $" {run.Reowned.Count} existing row(s) owned by someone other than the {OwnerTeamLabel} were re-owned to it " +
                    $"(read back; no other column written): {string.Join("; ", run.Reowned)}.";
            }

            return AppConfigSeederResult.Ok(text, BuildEvidence(run.Labels(), unchanged, drift, run.Reowned));
        }
        catch (SeedFailure failure)
        {
            return AppConfigSeederResult.Failed($"search-index catalog seed FAILED: {failure.Message}{CreatedSoFar(run)}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return AppConfigSeederResult.Failed($"search-index catalog seed FAILED: {ex.GetType().Name}: {ex.Message}{CreatedSoFar(run)}");
        }
    }

    /// <summary>
    /// Why the seeded index names cannot be used, or null: each must be one H2b verified on this stamp
    /// (<c>InterStepState.AiSearchIndexNames</c>) and a canonical, non-retired name.
    /// </summary>
    private string? IndexNamesProblem(IReadOnlyList<string>? verified)
    {
        if (verified is null || verified.Count == 0)
        {
            return "InterStepState.AiSearchIndexNames is missing or empty. H2b records the indexes it verified before H12b; re-run H2b.";
        }

        foreach (var name in SeedRows.Select(s => s.IndexName).Distinct(StringComparer.Ordinal))
        {
            if (!_catalog.CanonicalIndexNames.Contains(name, StringComparer.Ordinal) || _catalog.IsRetired(name))
            {
                return $"the seeded index '{name}' is not a canonical, non-retired index (ICanonicalIndexCatalog).";
            }

            if (!verified.Contains(name, StringComparer.Ordinal))
            {
                return $"InterStepState.AiSearchIndexNames lacks '{name}', so H2b did not verify it on this stamp's search service; re-run H2b.";
            }
        }

        return null;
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

    /// <summary>Whether a live row has the seed row's key (index name, target entity type).</summary>
    private static bool IsKeyOf(JsonElement live, CatalogSeedRow seed)
        => string.Equals(Text(live, "sprk_searchindexname"), seed.IndexName, StringComparison.OrdinalIgnoreCase)
           && Int(live, "sprk_targetentitytype") == seed.TargetEntityType;

    /// <summary>Every managed column of a live row that differs from the seed (empty when it matches). The key columns match by definition.</summary>
    private static IEnumerable<string> Differences(CatalogRow expected, JsonElement live)
    {
        if (!string.Equals(Text(live, "sprk_displayname"), expected.Seed.DisplayName, StringComparison.Ordinal))
        {
            yield return $"sprk_displayname live='{Text(live, "sprk_displayname")}' seed='{expected.Seed.DisplayName}'";
        }

        if (!string.Equals(Text(live, "sprk_endpoint")?.Trim().TrimEnd('/'), expected.Endpoint, StringComparison.OrdinalIgnoreCase))
        {
            yield return $"sprk_endpoint live='{Text(live, "sprk_endpoint")}' seed='{expected.Endpoint}'";
        }

        if (Int(live, "sprk_displayorder") != expected.Seed.DisplayOrder)
        {
            yield return $"sprk_displayorder live='{Int(live, "sprk_displayorder")?.ToString(CultureInfo.InvariantCulture)}' seed='{expected.Seed.DisplayOrder}'";
        }

        if ((Bool(live, "sprk_isdefault") ?? false) != expected.IsDefault)
        {
            yield return $"sprk_isdefault live='{Bool(live, "sprk_isdefault")}' seed='{expected.IsDefault}'";
        }

        if (Int(live, "statecode") != 0)
        {
            yield return $"statecode live='{Int(live, "statecode")?.ToString(CultureInfo.InvariantCulture)}' seed='0' (inactive: the allow-list and the picker skip it)";
        }
    }

    /// <summary>
    /// Creates one missing row owned by the team, then reads it back. Null when it reads back as written. Any other read-back (an
    /// owner that is not the team, a managed column that differs, a missing row, a GET that fails or throws) deletes every row this
    /// run created (see <see cref="RemoveCreatedRowsAsync"/>) and fails, so a resume never finds an unverified row as an existing one.
    /// </summary>
    private async Task<AppConfigSeederResult?> CreateAndReadBackAsync(
        Uri envUri, string bearerToken, CatalogRow row, Guid teamId, SeedRun run, CancellationToken cancellationToken)
    {
        using (var postRequest = BuildRequest(HttpMethod.Post, "sprk_aisearchindexes", envUri, bearerToken))
        {
            postRequest.Content = JsonContent.Create(IndexRowCreateBody(row, teamId));
            postRequest.Headers.Add("Prefer", "return=representation");
            using var postResponse = await _httpClient.SendAsync(postRequest, cancellationToken).ConfigureAwait(false);
            var createdText = await postResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!postResponse.IsSuccessStatusCode)
            {
                throw new SeedFailure(
                    $"POST {Api}{EntitySet} ({row.Seed.Label}) returned {(int)postResponse.StatusCode} {postResponse.StatusCode}. " +
                    $"Body: {FixedGridConfigurationDefinition.Truncate(createdText)}");
            }

            if (CreatedId(createdText) is not { } createdId)
            {
                throw new SeedFailure(
                    $"POST {Api}{EntitySet} ({row.Seed.Label}) succeeded but returned no sprk_aisearchindexid, so its owner cannot be read back.");
            }

            run.Created.Add((createdId, row.Seed.Label));
        }

        var (id, _) = run.Created[^1];
        string problem;
        var ownerMismatch = false;
        try
        {
            var readBack = await RowByIdAsync(envUri, bearerToken, id, cancellationToken).ConfigureAwait(false);
            if (readBack is null)
            {
                problem = $"read-back: the {row.Seed.Label} row {id:D} this run created is absent.";
            }
            else if (!IsOwnedBy(readBack.Value, teamId))
            {
                ownerMismatch = true;
                problem = $"the {row.Seed.Label} row {id:D} this run created is owned by '{Text(readBack.Value, "_ownerid_value") ?? "(unreadable)"}', " +
                    $"not the {OwnerTeamLabel} {teamId:D} (FR-39).";
            }
            else if (Differences(row, readBack.Value).ToList() is { Count: > 0 } differences)
            {
                problem = $"the {row.Seed.Label} row {id:D} this run created reads back differently from what was written: {string.Join(", ", differences)}.";
            }
            else
            {
                return null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SeedFailure or HttpRequestException or TaskCanceledException or JsonException)
        {
            problem = ex is SeedFailure
                ? $"read-back of the {row.Seed.Label} row {id:D} this run created failed: {ex.Message}"
                : $"read-back of the {row.Seed.Label} row {id:D} this run created failed: {ex.GetType().Name}: {ex.Message}";
        }

        // A row this run created that is not verified is never left for a resume to find as an existing row.
        var (removed, left) = await RemoveCreatedRowsAsync(envUri, bearerToken, run, cancellationToken).ConfigureAwait(false);
        if (left.Count == 0)
        {
            return AppConfigSeederResult.Failed(
                $"search-index catalog seed FAILED: {problem} The {removed.Count} row(s) this run created were deleted " +
                $"({string.Join(", ", removed)}), so a resume re-creates them under the team." +
                (ownerMismatch
                    ? " The seeder does not retry under another owner: check that the team holds the Customer Configuration Owner role (H7c) and resume."
                    : string.Empty));
        }

        return AppConfigSeederResult.Failed(
            $"search-index catalog seed FAILED: {problem} {left.Count} row(s) this run created could not be removed: {string.Join("; ", left)}. " +
            "A resume would find them as existing rows and keep them unverified, so an operator must delete them or re-own them to " +
            $"the {OwnerTeamLabel} {teamId:D} before resuming." + (removed.Count > 0 ? $" Removed: {string.Join(", ", removed)}." : string.Empty));
    }

    /// <summary>
    /// Deletes every row this run created, newest first. A row already gone (404) counts as removed. Returns the rows removed and,
    /// for each row that could not be removed, its id and reason.
    /// </summary>
    private async Task<(List<string> Removed, List<string> Left)> RemoveCreatedRowsAsync(
        Uri envUri, string bearerToken, SeedRun run, CancellationToken cancellationToken)
    {
        var removed = new List<string>();
        var left = new List<string>();
        for (var i = run.Created.Count - 1; i >= 0; i--)
        {
            var (id, label) = run.Created[i];
            try
            {
                using var deleteRequest = FixedGridConfigurationDefinition.BuildRequest(HttpMethod.Delete, new Uri(envUri, $"{Api}{EntitySet}({id:D})"), bearerToken);
                using var deleteResponse = await _httpClient.SendAsync(deleteRequest, cancellationToken).ConfigureAwait(false);
                if (deleteResponse.IsSuccessStatusCode || deleteResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    removed.Add($"{EntitySet} {id:D} ({label})");
                    run.Created.RemoveAt(i);
                }
                else
                {
                    left.Add($"{EntitySet} {id:D} ({label}; DELETE returned {(int)deleteResponse.StatusCode} {deleteResponse.StatusCode})");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                left.Add($"{EntitySet} {id:D} ({label}; DELETE infrastructure error: {ex.GetType().Name}: {ex.Message})");
            }
        }

        if (left.Count > 0)
        {
            _logger.LogWarning("H12b search-index catalog seeder could not remove {Count} unverified row(s) it created: {Rows}", left.Count, string.Join("; ", left));
        }

        return (removed, left);
    }

    /// <summary>A new catalog row, owned on the create by the Customer Configuration Owners team (FR-39).</summary>
    private static Dictionary<string, object?> IndexRowCreateBody(CatalogRow row, Guid teamId) => new(StringComparer.Ordinal)
    {
        ["sprk_searchindexname"] = row.Seed.IndexName,
        ["sprk_displayname"] = row.Seed.DisplayName,
        ["sprk_endpoint"] = row.Endpoint,
        ["sprk_targetentitytype"] = row.Seed.TargetEntityType,
        ["sprk_displayorder"] = row.Seed.DisplayOrder,
        ["sprk_isdefault"] = row.IsDefault,
        ["ownerid@odata.bind"] = $"/teams({teamId:D})",
    };

    /// <summary>
    /// Re-owns one existing row to the team (design §13.3a; owner decision 2026-12-01): a conditional PATCH (<c>If-Match: *</c>, so a
    /// row deleted since the read is never re-created) whose body is the owner bind alone (<see cref="ReownBody"/>), then the owner
    /// read back. Throws a <see cref="SeedFailure"/> on a refused PATCH, a missing row or another owner after it; nothing is deleted.
    /// </summary>
    private async Task ReownAsync(
        Uri envUri, string bearerToken, Guid id, string? owner, string label, Guid teamId, SeedRun run, CancellationToken cancellationToken)
    {
        var what = $"re-owning the existing {label} row {id:D} (owned by '{owner ?? "(unreadable)"}') to the {OwnerTeamLabel} {teamId:D}";
        var done = run.Reowned.Count > 0 ? $" Re-owned before the failure: {string.Join("; ", run.Reowned)}." : string.Empty;
        using (var patchRequest = BuildRequest(HttpMethod.Patch, $"{EntitySet}({id:D})", envUri, bearerToken))
        {
            patchRequest.Headers.Add("If-Match", "*");
            patchRequest.Content = JsonContent.Create(ReownBody(teamId));
            HttpResponseMessage patchSent;
            try
            {
                patchSent = await _httpClient.SendAsync(patchRequest, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new SeedFailure(
                    $"{what} failed: PATCH infrastructure error: {ex.GetType().Name}: {ex.Message}. The PATCH may or may not have been applied; " +
                    "a resume reads the row again and re-owns it if needed. No other column of the row was written." + done);
            }

            using var patchResponse = patchSent;
            if (!patchResponse.IsSuccessStatusCode)
            {
                var body = await patchResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new SeedFailure(
                    $"{what} failed: PATCH returned {(int)patchResponse.StatusCode} {patchResponse.StatusCode}. Body: {FixedGridConfigurationDefinition.Truncate(body)}. " +
                    "No other column of the row was written. Check that the team holds the Customer Configuration Owner role (H7c)." + done);
            }
        }

        JsonElement? readBack;
        try
        {
            readBack = await RowByIdAsync(envUri, bearerToken, id, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SeedFailure or HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new SeedFailure(
                $"{what} failed: the PATCH was accepted but the owner read-back failed ({(ex is SeedFailure ? ex.Message : $"{ex.GetType().Name}: {ex.Message}")}), " +
                "so the re-own is unverified; a resume reads the row again and re-owns it if needed. No other column of the row was written." + done);
        }

        if (readBack is null || !IsOwnedBy(readBack.Value, teamId))
        {
            throw new SeedFailure(
                $"{what} failed: the row reads back " +
                (readBack is null ? "absent" : $"owned by '{Text(readBack.Value, "_ownerid_value") ?? "(unreadable)"}'") +
                $", not owned by the team (FR-39). No other column of the row was written." + done);
        }

        run.Reowned.Add($"{label} ({id:D}), was '{owner ?? "(unreadable)"}'");
    }

    /// <summary>The re-own body of an existing catalog row: the owner bind to the Customer Configuration Owners team, and nothing
    /// else, so no other column of an existing row is ever written (FR-39, design §13.3a).</summary>
    private static Dictionary<string, object?> ReownBody(Guid teamId) => new(StringComparer.Ordinal)
    {
        ["ownerid@odata.bind"] = $"/teams({teamId:D})",
    };

    private static bool IsOwnedBy(JsonElement row, Guid teamId)
        => Guid.TryParse(Text(row, "_ownerid_value"), out var owner) && owner == teamId;

    private static string Describe(JsonElement row)
        => $"'{Text(row, "sprk_searchindexname")}' type {Int(row, "sprk_targetentitytype")?.ToString(CultureInfo.InvariantCulture) ?? "(none)"} " +
           $"({Text(row, "sprk_aisearchindexid") ?? "id unreadable"})";

    /// <summary>
    /// Every row of the table, active and inactive (the table is a short catalog), following <c>@odata.nextLink</c> on the same
    /// environment only. A response without a value array is unreadable, never "no rows".
    /// </summary>
    private async Task<List<JsonElement>> AllRowsAsync(Uri envUri, string bearerToken, CancellationToken cancellationToken)
    {
        var rows = new List<JsonElement>();
        Uri? next = new(envUri, $"{Api}{EntitySet}?$select={RowSelect}");
        while (next is not null)
        {
            using var document = await GetJsonAsync(next, bearerToken, cancellationToken).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                throw new SeedFailure($"GET {next.AbsolutePath} returned no value array.");
            }

            rows.AddRange(value.EnumerateArray().Select(e => e.Clone()));
            next = null;
            if (document.RootElement.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String)
            {
                if (!Uri.TryCreate(link.GetString(), UriKind.Absolute, out var linkUri)
                    || !string.Equals(linkUri.GetLeftPart(UriPartial.Authority), envUri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                {
                    throw new SeedFailure($"GET {Api}{EntitySet} returned a next page link outside the environment ('{link.GetString()}').");
                }

                next = linkUri;
            }
        }

        return rows;
    }

    /// <summary>The row with this id, or null when the table has none.</summary>
    private async Task<JsonElement?> RowByIdAsync(Uri envUri, string bearerToken, Guid id, CancellationToken cancellationToken)
    {
        var filter = $"sprk_aisearchindexid eq {id:D}";
        using var document = await GetJsonAsync(
            new Uri(envUri, $"{Api}{EntitySet}?$select={RowSelect}&$filter={Uri.EscapeDataString(filter)}"), bearerToken, cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw new SeedFailure($"read-back GET {Api}{EntitySet} ({id:D}) returned no value array.");
        }

        return value.GetArrayLength() == 0 ? null : value[0].Clone();
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, string bearerToken, CancellationToken cancellationToken)
    {
        using var request = FixedGridConfigurationDefinition.BuildRequest(HttpMethod.Get, uri, bearerToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new SeedFailure($"GET {uri.AbsolutePath} returned {(int)response.StatusCode} {response.StatusCode}. Body: {FixedGridConfigurationDefinition.Truncate(text)}");
        }

        return JsonDocument.Parse(text);
    }

    /// <summary>A request to an entity set of the environment (the create shape: method, then the literal entity set).</summary>
    private static HttpRequestMessage BuildRequest(HttpMethod method, string entitySet, Uri envUri, string bearerToken)
        => FixedGridConfigurationDefinition.BuildRequest(method, new Uri(envUri, Api + entitySet), bearerToken);

    /// <summary>The id of a created row from its return=representation body; null when absent or not a GUID.</summary>
    private static Guid? CreatedId(string createdText)
    {
        try
        {
            using var createdDoc = JsonDocument.Parse(createdText);
            return createdDoc.RootElement.TryGetProperty("sprk_aisearchindexid", out var idEl)
                   && idEl.ValueKind == JsonValueKind.String && Guid.TryParse(idEl.GetString(), out var id) && id != Guid.Empty
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The rows this run created (every POST that returned an id), appended to a failure so an operator sees them. A row reaches
    /// this text only verified: a read-back failure deletes the run's rows and returns its own failure.
    /// </summary>
    private static string CreatedSoFar(SeedRun run)
        => run.Created.Count == 0
            ? " Every key is find-then-create-if-missing, so a resume is safe."
            : $" Created before the failure (owned by the team and read back): {string.Join(", ", run.Labels())}; a resume creates only the missing keys.";

    private static JsonElement BuildEvidence(IReadOnlyList<string> created, int unchanged, IReadOnlyList<string> drift, IReadOnlyList<string> reowned)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { created, unchanged, drift, reowned }));
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement row, string column)
        => row.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement row, string column)
        => row.TryGetProperty(column, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static bool? Bool(JsonElement row, string column)
        => row.TryGetProperty(column, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    /// <summary>One picker row this scope maintains (the key is <see cref="IndexName"/> + <see cref="TargetEntityType"/>).</summary>
    /// <param name="IndexName">The Azure AI Search index (<c>sprk_searchindexname</c>).</param>
    /// <param name="DisplayName">The picker's label (<c>sprk_displayname</c>).</param>
    /// <param name="TargetEntityType">The <c>sprk_targetentitytype</c> option value; its label routes the picker's search.</param>
    /// <param name="DisplayOrder">The picker's order (<c>sprk_displayorder</c>).</param>
    /// <param name="IsDefaultCandidate">The row created as the default when no other active row is the default.</param>
    internal sealed record CatalogSeedRow(string IndexName, string DisplayName, int TargetEntityType, int DisplayOrder, bool IsDefaultCandidate)
    {
        /// <summary>The key as the diagnostics name it.</summary>
        public string Label => $"{IndexName}/{DisplayName} ({TargetEntityType.ToString(CultureInfo.InvariantCulture)})";
    }

    /// <summary>One catalog row as this run writes (or expects) it.</summary>
    private sealed record CatalogRow(CatalogSeedRow Seed, string Endpoint, bool IsDefault);

    /// <summary>One <see cref="SeedAsync"/> run: the rows it created (newest last), for removal and the diagnostic, and the existing
    /// rows it re-owned to the team. It holds no token.</summary>
    private sealed class SeedRun
    {
        public List<(Guid Id, string Label)> Created { get; } = new();

        public List<string> Reowned { get; } = new();

        /// <summary>The created rows as the diagnostics name them.</summary>
        public List<string> Labels() => Created.Select(c => $"{c.Label} ({c.Id:D})").ToList();
    }

    /// <summary>A refusal the seed reports as <see cref="AppConfigSeederStatus.Failed"/> with this message.</summary>
    private sealed class SeedFailure(string message) : Exception(message);
}
