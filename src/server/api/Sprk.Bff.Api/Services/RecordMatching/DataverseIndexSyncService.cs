using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.RecordMatching;

/// <summary>
/// Syncs Dataverse records (Matters, Projects, Invoices, Contacts, Accounts) to Azure AI Search index on demand (the admin re-sync).
/// Enables record matching for document intelligence features.
/// </summary>
/// <remarks>
/// GitHub #3655: this service no longer writes the index its own way. It reads Dataverse and hands every record to the scheduled job's
/// writer: <see cref="RecordSyncJob.Entities"/> says what to read, <see cref="RecordSyncJob.MapToSearchDocument"/> maps a record and
/// <see cref="RecordSyncJob.WriteBatchWithRetryAsync"/> uploads it. Both paths therefore emit the same fields for the same record
/// (including <c>privilege_group_ids</c> and <c>tenantId</c>). The job's <c>SearchIndexDocument</c> counterpart is a read model only.
/// <para><b>MigrationGuard (data onboarding task 016, FR-19, owner decision E-5).</b> This service writes the same index as
/// <see cref="RecordSyncJob"/>, so it asks the same guard through the same two helpers
/// (<see cref="RecordSyncJob.WithGuardColumnsAsync"/>, <see cref="RecordSyncJob.DropSuppressedAsync"/>): a record of an unreleased import
/// batch is not indexed by the bulk, the incremental or the single-record sync, and one whose batch status cannot be read is not indexed
/// either (fail closed; run the sync again). The single-record sync logs the skip with the record id and the reason code. After release
/// the admin re-sync indexes a record as before (task 062's release resync can use this path).</para>
/// </remarks>
public class DataverseIndexSyncService : IDataverseIndexSyncService
{
    private readonly HttpClient _httpClient;
    private readonly SearchClient _searchClient;
    private readonly SearchIndexClient _indexClient;
    private readonly DocumentIntelligenceOptions _options;
    private readonly ILogger<DataverseIndexSyncService> _logger;
    private readonly IConfiguration _configuration;
    private readonly TokenCredential _credential;
    private readonly MigrationGuard _migrationGuard;
    private AccessToken? _currentToken;
    private readonly string _apiUrl;

    public DataverseIndexSyncService(
        HttpClient httpClient,
        IOptions<DocumentIntelligenceOptions> options,
        IConfiguration configuration,
        TokenCredential credential,
        ILogger<DataverseIndexSyncService> logger,
        MigrationGuard migrationGuard)
        : this(httpClient, options.Value, configuration, credential, logger, migrationGuard, CreateSearchClients(options.Value, configuration, credential))
    {
    }

    /// <summary>Test seam: the same service over search clients the caller supplies (an in-memory index transport).</summary>
    internal DataverseIndexSyncService(
        HttpClient httpClient,
        DocumentIntelligenceOptions options,
        IConfiguration configuration,
        TokenCredential credential,
        ILogger<DataverseIndexSyncService> logger,
        MigrationGuard migrationGuard,
        (SearchClient Search, SearchIndexClient Index) searchClients)
    {
        _migrationGuard = migrationGuard ?? throw new ArgumentNullException(nameof(migrationGuard));
        _httpClient = httpClient;
        _options = options;
        _configuration = configuration;
        _logger = logger;
        _credential = credential;
        _searchClient = searchClients.Search;
        _indexClient = searchClients.Index;

        // Initialize Dataverse connection
        var dataverseUrl = configuration["Dataverse:ServiceUrl"]
            ?? throw new InvalidOperationException("Dataverse:ServiceUrl configuration is required");

        _apiUrl = $"{dataverseUrl.TrimEnd('/')}/api/data/v9.2";

        // The trailing slash keeps "v9.2" in every relative request: without it the base's last segment is replaced, and a read of
        // "sprk_matters" goes to /api/data/sprk_matters.
        _httpClient.BaseAddress = new Uri(_apiUrl + "/");
        _httpClient.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
        _httpClient.DefaultRequestHeaders.Add("OData-Version", "4.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        // The same Prefer the scheduled job sends: lookup names arrive as formatted values, so a MergeOrUpload from this path carries the
        // organizations and people the job wrote instead of emptying them (task 042). Page size is not set here, as before.
        _httpClient.DefaultRequestHeaders.Add("Prefer", RecordSyncJob.FormattedValuePreference);

        _logger.LogInformation("Initialized DataverseIndexSyncService for index {IndexName}", _options.AiSearchIndexName);
    }

    private static (SearchClient Search, SearchIndexClient Index) CreateSearchClients(
        DocumentIntelligenceOptions options,
        IConfiguration configuration,
        TokenCredential credential)
    {
        // Initialize Azure AI Search clients
        var searchEndpoint = options.AiSearchEndpoint
            ?? throw new InvalidOperationException("DocumentIntelligence:AiSearchEndpoint is required for record matching");
        // auth-v4 task 053 (FR-E4): the key is optional now - absent selects Entra (managed identity)
        // via the shared SearchClientFactory. It previously threw, which made the admin key mandatory.
        var searchKey = options.AiSearchKey;

        return (
            Sprk.Bff.Api.Infrastructure.Auth.SearchClientFactory.CreateSearchClient(
                new Uri(searchEndpoint), options.AiSearchIndexName, searchKey, configuration, credential),
            Sprk.Bff.Api.Infrastructure.Auth.SearchClientFactory.CreateIndexClient(
                new Uri(searchEndpoint), searchKey, configuration, credential));
    }

    private async Task EnsureAuthenticatedAsync(CancellationToken ct)
    {
        if (_currentToken == null || _currentToken.Value.ExpiresOn <= DateTimeOffset.UtcNow.AddMinutes(5))
        {
            var baseUrl = _apiUrl.Replace("/api/data/v9.2", "");
            var scope = $"{baseUrl}/.default";
            _currentToken = await _credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), ct);
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _currentToken.Value.Token);
            _logger.LogDebug("Refreshed Dataverse access token for index sync");
        }
    }

    /// <summary>The record types an admin sync accepts: the scheduled job's catalogue, so there is one list of what the index holds.</summary>
    private static EntityConfig? FindEntity(string entityName) =>
        RecordSyncJob.Entities.FirstOrDefault(e => string.Equals(e.EntityLogicalName, entityName, StringComparison.Ordinal));

    public async Task<IndexSyncResult> BulkSyncAsync(IEnumerable<string>? recordTypes = null, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = new IndexSyncResult();
        var typesToSync = recordTypes?.ToList() ?? RecordSyncJob.Entities.Select(e => e.EntityLogicalName).ToList();

        _logger.LogInformation("Starting bulk sync for record types: {Types}", string.Join(", ", typesToSync));

        try
        {
            await EnsureAuthenticatedAsync(cancellationToken);

            var allDocuments = new List<RecordSearchDocument>();

            foreach (var entityName in typesToSync)
            {
                var config = FindEntity(entityName);
                if (config is null)
                {
                    _logger.LogWarning("Unsupported entity type: {EntityName}", entityName);
                    result.Errors.Add($"Unsupported entity type: {entityName}");
                    continue;
                }

                try
                {
                    var documents = await FetchAndTransformRecordsAsync(config, null, cancellationToken);
                    allDocuments.AddRange(documents);
                    result.RecordsByType[entityName] = documents.Count;
                    _logger.LogInformation("Fetched {Count} records for {EntityName}", documents.Count, entityName);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to fetch records for {EntityName}", entityName);
                    result.Errors.Add($"Failed to fetch {entityName}: {ex.Message}");
                }
            }

            result.RecordsProcessed = allDocuments.Count;

            // Upload to search index in batches
            if (allDocuments.Count > 0)
            {
                var indexed = await UploadViaSharedWriterAsync(allDocuments, cancellationToken);
                result.RecordsIndexed = indexed;
                result.RecordsFailed = allDocuments.Count - indexed;
            }

            result.Success = result.Errors.Count == 0 && result.RecordsFailed == 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Bulk sync failed");
            result.Errors.Add($"Bulk sync failed: {ex.Message}");
            result.Success = false;
        }

        stopwatch.Stop();
        result.Duration = stopwatch.Elapsed;

        _logger.LogInformation(
            "Bulk sync completed: {Processed} processed, {Indexed} indexed, {Failed} failed in {Duration}",
            result.RecordsProcessed, result.RecordsIndexed, result.RecordsFailed, result.Duration);

        return result;
    }

    public async Task<IndexSyncResult> IncrementalSyncAsync(DateTimeOffset since, IEnumerable<string>? recordTypes = null, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = new IndexSyncResult();
        var typesToSync = recordTypes?.ToList() ?? RecordSyncJob.Entities.Select(e => e.EntityLogicalName).ToList();

        _logger.LogInformation("Starting incremental sync since {Since} for types: {Types}", since, string.Join(", ", typesToSync));

        try
        {
            await EnsureAuthenticatedAsync(cancellationToken);

            var allDocuments = new List<RecordSearchDocument>();

            foreach (var entityName in typesToSync)
            {
                var config = FindEntity(entityName);
                if (config is null)
                {
                    continue;
                }

                try
                {
                    var documents = await FetchAndTransformRecordsAsync(config, since, cancellationToken);
                    allDocuments.AddRange(documents);
                    result.RecordsByType[entityName] = documents.Count;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to fetch records for {EntityName}", entityName);
                    result.Errors.Add($"Failed to fetch {entityName}: {ex.Message}");
                }
            }

            result.RecordsProcessed = allDocuments.Count;

            if (allDocuments.Count > 0)
            {
                var indexed = await UploadViaSharedWriterAsync(allDocuments, cancellationToken);
                result.RecordsIndexed = indexed;
                result.RecordsFailed = allDocuments.Count - indexed;
            }

            result.Success = result.Errors.Count == 0 && result.RecordsFailed == 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Incremental sync failed");
            result.Errors.Add($"Incremental sync failed: {ex.Message}");
            result.Success = false;
        }

        stopwatch.Stop();
        result.Duration = stopwatch.Elapsed;

        return result;
    }

    public async Task SyncRecordAsync(string entityName, Guid recordId, CancellationToken cancellationToken = default)
    {
        var config = FindEntity(entityName);
        if (config is null)
        {
            _logger.LogWarning("Cannot sync unsupported entity type: {EntityName}", entityName);
            return;
        }

        await EnsureAuthenticatedAsync(cancellationToken);

        // MigrationGuard (task 016): the batch lookup where this environment has it.
        var query = await RecordSyncJob.WithGuardColumnsAsync(_migrationGuard, config, cancellationToken);
        var url = $"{query.EntitySetName}({recordId})?$select={query.SelectFields}";
        var response = await _httpClient.GetAsync(url, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Record not found: {EntityName}/{RecordId}", entityName, recordId);
            return;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var parsed = JsonDocument.Parse(json);

        // MigrationGuard (task 016): a record of an unreleased import batch (or of one whose status cannot be read) is skipped and
        // logged with its id and the reason code; it is indexed once its batch is released.
        var guarded = await RecordSyncJob.DropSuppressedAsync(
            _migrationGuard, _logger, nameof(DataverseIndexSyncService), config, [parsed.RootElement], cancellationToken, LogLevel.Information);
        if (guarded.Kept.Count == 0)
        {
            return;
        }

        var document = RecordSyncJob.MapToSearchDocument(parsed.RootElement, config, TenantId());
        var accepted = await RecordSyncJob.WriteBatchWithRetryAsync(
            _searchClient, new[] { document }, entityName, _logger, TimeProvider.System, cancellationToken);

        if (accepted == 1)
        {
            _logger.LogInformation("Synced record {EntityName}/{RecordId}", entityName, recordId);
        }
        else
        {
            _logger.LogWarning("The index rejected record {EntityName}/{RecordId}", entityName, recordId);
        }
    }

    public async Task RemoveRecordAsync(string entityName, Guid recordId, CancellationToken cancellationToken = default)
    {
        var documentId = $"{entityName}_{recordId}";
        await _searchClient.DeleteDocumentsAsync("id", new[] { documentId }, cancellationToken: cancellationToken);
        _logger.LogInformation("Removed record from index: {DocumentId}", documentId);
    }

    public async Task<IndexSyncStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var status = new IndexSyncStatus
        {
            IndexName = _options.AiSearchIndexName
        };

        try
        {
            var indexStats = await _indexClient.GetIndexStatisticsAsync(_options.AiSearchIndexName, cancellationToken);
            status.DocumentCount = indexStats.Value.DocumentCount;
            status.IsHealthy = true;

            // customer-provisioning-orchestration-r1 §4D tenant-isolation invariant I2 / FR-29
            // (task 065): scope the facet count to this BFF's tenant. The BFF runs against a
            // single Dataverse environment which is itself tied to one Azure AD tenant; the
            // canonical tenant source is AzureAd:TenantId (same source the write side uses in
            // RecordSyncJob.MapToSearchDocument when it stamps `tenantId` onto each indexed record).
            // Without this filter the status counts would include documents from other tenants
            // once the records index moves to a shared-index-multi-tenant shape.
            var tenantId = TenantId();
            var statusFilter = string.IsNullOrEmpty(tenantId)
                ? null
                : $"tenantId eq '{tenantId.Replace("'", "''")}'";

            // Get document counts by type using facets
            var searchOptions = new SearchOptions
            {
                Size = 0,
                Facets = { "recordType" },
                Filter = statusFilter
            };

            var results = await _searchClient.SearchAsync<SearchIndexDocument>("*", searchOptions, cancellationToken);

            if (results.Value.Facets.TryGetValue("recordType", out var facets))
            {
                foreach (var facet in facets)
                {
                    status.DocumentsByType[facet.Value.ToString()!] = (int)(facet.Count ?? 0);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get index status");
            status.IsHealthy = false;
        }

        return status;
    }

    private async Task<List<RecordSearchDocument>> FetchAndTransformRecordsAsync(
        EntityConfig config,
        DateTimeOffset? modifiedSince,
        CancellationToken cancellationToken)
    {
        var documents = new List<RecordSearchDocument>();
        var tenantId = TenantId();

        // MigrationGuard (task 016): the batch lookup where this environment has it (the select), and the records of an unreleased
        // import batch dropped from each page before they are mapped.
        config = await RecordSyncJob.WithGuardColumnsAsync(_migrationGuard, config, cancellationToken);
        var filter = modifiedSince.HasValue
            ? $"modifiedon gt {modifiedSince.Value:yyyy-MM-ddTHH:mm:ssZ}"
            : null;

        var url = $"{config.EntitySetName}?$select={config.SelectFields}";
        if (!string.IsNullOrEmpty(filter))
        {
            url += $"&$filter={filter}";
        }

        string? nextLink = url;

        while (!string.IsNullOrEmpty(nextLink))
        {
            var response = await _httpClient.GetAsync(nextLink, cancellationToken);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("value", out var records))
            {
                var guarded = await RecordSyncJob.DropSuppressedAsync(
                    _migrationGuard, _logger, nameof(DataverseIndexSyncService), config, records.EnumerateArray(), cancellationToken);
                foreach (var record in guarded.Kept)
                {
                    documents.Add(RecordSyncJob.MapToSearchDocument(record, config, tenantId));
                }
            }

            // Handle paging
            nextLink = doc.RootElement.TryGetProperty("@odata.nextLink", out var nextLinkElement)
                ? nextLinkElement.GetString()
                : null;
        }

        return documents;
    }

    /// <summary>
    /// FR-12: the tenant stamped onto each indexed record, so the records-index can enforce tenant isolation at the search layer. The BFF
    /// runs against a single Dataverse environment which is itself tied to one Azure AD tenant; the canonical tenant source is
    /// AzureAd:TenantId (the source <see cref="RecordSyncJob"/> uses too).
    /// </summary>
    private string TenantId() => _configuration["AzureAd:TenantId"] ?? string.Empty;

    /// <summary>
    /// Hands the documents to the scheduled job's writer, one batch at a time, and returns how many the index accepted. A batch that cannot
    /// be written is logged and counted as failed, and the next batch is still tried (the admin result reports <c>RecordsFailed</c>).
    /// </summary>
    private async Task<int> UploadViaSharedWriterAsync(List<RecordSearchDocument> documents, CancellationToken cancellationToken)
    {
        var indexed = 0;

        foreach (var group in documents.GroupBy(d => d.RecordType, StringComparer.Ordinal))
        {
            var ofType = group.ToList();
            for (var i = 0; i < ofType.Count; i += RecordSyncJob.AiSearchBatchSize)
            {
                var batch = ofType.GetRange(i, Math.Min(RecordSyncJob.AiSearchBatchSize, ofType.Count - i));

                try
                {
                    indexed += await RecordSyncJob.WriteBatchWithRetryAsync(
                        _searchClient, batch, group.Key, _logger, TimeProvider.System, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to upload a batch of {Count} {EntityName} documents starting at {Index}", batch.Count, group.Key, i);
                }
            }
        }

        return indexed;
    }
}
