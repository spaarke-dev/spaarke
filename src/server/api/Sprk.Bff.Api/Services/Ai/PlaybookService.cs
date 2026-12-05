using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Service for managing analysis playbooks in Dataverse.
/// Uses Web API for CRUD operations and N:N relationship management.
/// </summary>
public class PlaybookService : IPlaybookService
{
    private readonly HttpClient _httpClient;
    private readonly string _apiUrl;
    private readonly TokenCredential _credential;
    private readonly ILogger<PlaybookService> _logger;
    private readonly ITenantCache _cache;

    // NFR-08 system-level cache allow-listed (FR-05 redis remediation r1):
    // IPlaybookService.GetByNameAsync(name) has no tenantId in scope — playbook-by-name lookup
    // is org-wide per ADR-029 (single Redis instance per BFF org). Using the "system" sentinel
    // as the ITenantCache tenant scope preserves the wrapper invariant while documenting the
    // system-level cache exception. On-wire key: spaarke:tenant:system:playbook-by-name:{name}:v1
    private const string SystemTenantSentinel = "system";
    private const string CacheResource = "playbook-by-name";
    private const int CacheVersion = 1;
    private AccessToken? _currentToken;

    // internal (task 162): PlaybookAuthorizationFilter.BuildPlaybookUseCheckAsync asks Dataverse about the playbook
    // row through this set name — one literal, never a second copy.
    internal const string EntitySetName = "sprk_analysisplaybooks";
    private const string EntityLogicalName = "sprk_analysisplaybook";

    // N:N relationship names (from Task 020 verification)
    private const string ActionRelationship = "sprk_analysisplaybook_action";
    private const string SkillRelationship = "sprk_playbook_skill";
    private const string KnowledgeRelationship = "sprk_playbook_knowledge";
    private const string ToolRelationship = "sprk_playbook_tool";

    // sprk_indexstatus option codes (chat-routing-redesign-r1 FR-13, task 030 schema
    // verification). The write side was deleted by spaarke-ai-architecture-redesign-r1
    // task 035 / FR-P2-06 with the playbook-embeddings jobs; the codes remain the single
    // source of truth for reading the Dataverse option-set values.
    private const int IndexStatusNotIndexed = 100_000_000;
    private const int IndexStatusPending = 100_000_001;
    private const int IndexStatusIndexed = 100_000_002;
    private const int IndexStatusStale = 100_000_003;
    private const int IndexStatusFailed = 100_000_004;

    /// <summary>
    /// Default <c>sprk_indexstatus</c> value for newly-created or never-indexed playbooks.
    /// Public — kept as the shared default after the FR-13 drift job was deleted (task 035).
    /// </summary>
    public const int NotIndexedCode = IndexStatusNotIndexed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public PlaybookService(
        HttpClient httpClient,
        IConfiguration configuration,
        TokenCredential credential,
        ILogger<PlaybookService> logger,
        ITenantCache cache)
    {
        _httpClient = httpClient;
        _logger = logger;
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _credential = credential;

        var dataverseUrl = configuration["Dataverse:ServiceUrl"]
            ?? throw new InvalidOperationException("Dataverse:ServiceUrl configuration is required");

        // IMPORTANT: BaseAddress must end with trailing slash, otherwise relative URLs replace the last segment
        _apiUrl = $"{dataverseUrl.TrimEnd('/')}/api/data/v9.2/";

        _httpClient.BaseAddress = new Uri(_apiUrl);
        _httpClient.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
        _httpClient.DefaultRequestHeaders.Add("OData-Version", "4.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        _logger.LogInformation("Initialized PlaybookService - DataverseUrl: {DataverseUrl}, Constructed ApiUrl: {ApiUrl}, BaseAddress: {BaseAddress}",
            dataverseUrl, _apiUrl, _httpClient.BaseAddress);
    }

    private async Task EnsureAuthenticatedAsync(CancellationToken cancellationToken = default)
    {
        if (_currentToken == null || _currentToken.Value.ExpiresOn <= DateTimeOffset.UtcNow.AddMinutes(5))
        {
            var scope = $"{_apiUrl.Replace("/api/data/v9.2", "")}/.default";
            _currentToken = await _credential.GetTokenAsync(
                new TokenRequestContext([scope]),
                cancellationToken);

            _httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", _currentToken.Value.Token);

            _logger.LogDebug("Refreshed Dataverse access token for PlaybookService");
        }
    }

    /// <inheritdoc />
    public async Task<PlaybookResponse> CreatePlaybookAsync(
        SavePlaybookRequest request,
        Guid ownerSystemUserId,
        CancellationToken cancellationToken = default)
    {
        var payload = BuildCreatePayload(request, ownerSystemUserId);

        await EnsureAuthenticatedAsync(cancellationToken);

        _logger.LogInformation("Creating playbook: {Name} (owner systemuser {OwnerSystemUserId})", request.Name, ownerSystemUserId);

        var response = await _httpClient.PostAsJsonAsync(EntitySetName, payload, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();

        // Extract ID from OData-EntityId header
        var entityIdHeader = response.Headers.GetValues("OData-EntityId").FirstOrDefault()
            ?? throw new InvalidOperationException("Failed to get entity ID from response");
        var playbookId = Guid.Parse(entityIdHeader.Split('(', ')')[1]);

        _logger.LogInformation("Created playbook {Id}: {Name}", playbookId, request.Name);

        // Associate N:N relationships
        await AssociateRelationshipsAsync(playbookId, request, cancellationToken);

        // Return the created playbook
        return await GetPlaybookAsync(playbookId, cancellationToken)
            ?? throw new InvalidOperationException("Failed to retrieve created playbook");
    }

    /// <summary>
    /// The create body for a new playbook row, OWNED by <paramref name="ownerSystemUserId"/> — the person who asked for
    /// it, not the BFF application user the create runs as (gate D-G6-2).
    /// </summary>
    /// <remarks>
    /// <para>Every playbook route that changes a playbook (PUT, share, unshare, canvas, nodes) is OwnerOnly: the caller's
    /// systemuserid must equal <c>_ownerid_value</c> (task 164, owner round 12 item 6). A row left owned by the
    /// application user therefore could never be edited, shared or unshared by the person who created it.</para>
    /// <para>The owner is a USER, not a business-unit team (<c>RecordOwnershipResolver</c>
    /// is for records filed under business records): OwnerOnly compares a systemuserid, so a team owner would lock the
    /// row for everyone; and every live playbook is user-owned (task 164 note §3(e)).</para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="ownerSystemUserId"/> is empty — refused, never created
    /// app-owned (ADR-003).</exception>
    internal static Dictionary<string, object?> BuildCreatePayload(SavePlaybookRequest request, Guid ownerSystemUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ownerSystemUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A playbook is created for a person: the owner's systemuserid is required.", nameof(ownerSystemUserId));
        }

        // NOTE: sprk_istemplate removed until Dataverse schema is updated (causes 400 if column doesn't exist)
        var payload = new Dictionary<string, object?>
        {
            ["sprk_name"] = request.Name,
            ["sprk_description"] = request.Description,
            ["sprk_ispublic"] = request.IsPublic,
            ["ownerid@odata.bind"] = $"/systemusers({ownerSystemUserId})"
        };

        // Add output type lookup if provided
        if (request.OutputTypeId.HasValue)
        {
            payload["sprk_OutputTypeId@odata.bind"] = $"/sprk_aioutputtypes({request.OutputTypeId.Value})";
        }

        return payload;
    }

    /// <inheritdoc />
    public async Task<PlaybookResponse> UpdatePlaybookAsync(
        Guid playbookId,
        SavePlaybookRequest request,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        _logger.LogInformation("Updating playbook {Id}: {Name}", playbookId, request.Name);

        // Update playbook entity
        // NOTE: sprk_istemplate removed until Dataverse schema is updated (causes 400 if column doesn't exist)
        var payload = new Dictionary<string, object?>
        {
            ["sprk_name"] = request.Name,
            ["sprk_description"] = request.Description,
            ["sprk_ispublic"] = request.IsPublic
        };

        // Add output type lookup if provided
        if (request.OutputTypeId.HasValue)
        {
            payload["sprk_OutputTypeId@odata.bind"] = $"/sprk_aioutputtypes({request.OutputTypeId.Value})";
        }

        var url = $"{EntitySetName}({playbookId})";
        var response = await _httpClient.PatchAsJsonAsync(url, payload, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();

        _logger.LogInformation("Updated playbook {Id}", playbookId);

        // Update N:N relationships (clear existing and re-associate)
        await ClearRelationshipsAsync(playbookId, cancellationToken);
        await AssociateRelationshipsAsync(playbookId, request, cancellationToken);

        // Return the updated playbook
        return await GetPlaybookAsync(playbookId, cancellationToken)
            ?? throw new InvalidOperationException("Failed to retrieve updated playbook");
    }

    /// <inheritdoc />
    public async Task<PlaybookResponse?> GetPlaybookAsync(
        Guid playbookId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        // NOTE: OutputTypeId field removed - output types are N:N relationship, not lookup
        // NOTE: sprk_istemplate removed until Dataverse schema is updated
        // NOTE: sprk_jps_matching_metadata added by chat-routing-redesign-r1 task 031/036 — required by FR-10/FR-12
        // NOTE: sprk_indexstatus / sprk_indexhash / sprk_lastindexedat added by chat-routing-redesign-r1
        //       task 034 follow-up (Gap 2) — required by FR-13 drift detection and Gap 5 hash-on-index
        var select = "sprk_analysisplaybookid,sprk_name,sprk_description,sprk_jps_matching_metadata,sprk_indexstatus,sprk_indexhash,sprk_lastindexedat,sprk_ispublic,_ownerid_value,createdon,modifiedon,sprk_playbookcapabilities";
        var url = $"{EntitySetName}({playbookId})?$select={select}";

        var response = await _httpClient.GetAsync(url, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();

        var entity = await response.Content.ReadFromJsonAsync<PlaybookEntity>(JsonOptions, cancellationToken);
        if (entity == null) return null;

        // Load N:N relationships. #3731: the four reads are independent, so they are asked together (four at most, on the
        // one HttpClient, which supports concurrent sends) and every one is awaited before the response is built. Each read
        // keeps its own answer exactly as before (GetRelatedIdsAsync answers an empty list on a failure; anything it throws
        // still fails the whole load).
        var actionTask = GetRelatedIdsAsync(playbookId, ActionRelationship, "sprk_analysisactions", "sprk_analysisactionid", cancellationToken);
        var skillTask = GetRelatedIdsAsync(playbookId, SkillRelationship, "sprk_analysisskills", "sprk_analysisskillid", cancellationToken);
        var knowledgeTask = GetRelatedIdsAsync(playbookId, KnowledgeRelationship, "sprk_analysisknowledges", "sprk_analysisknowledgeid", cancellationToken);
        var toolTask = GetRelatedIdsAsync(playbookId, ToolRelationship, "sprk_analysistools", "sprk_analysistoolid", cancellationToken);
        await Task.WhenAll(actionTask, skillTask, knowledgeTask, toolTask);
        var actionIds = await actionTask;
        var skillIds = await skillTask;
        var knowledgeIds = await knowledgeTask;
        var toolIds = await toolTask;

        return new PlaybookResponse
        {
            Id = entity.Id,
            Name = entity.Name ?? string.Empty,
            Description = entity.Description,
            JpsMatchingMetadata = entity.JpsMatchingMetadata,
            IndexStatusCode = entity.IndexStatusCode ?? NotIndexedCode,
            IndexHash = entity.IndexHash,
            LastIndexedAt = entity.LastIndexedAt,
            OutputTypeId = entity.OutputTypeId,
            IsPublic = entity.IsPublic ?? false,
            IsTemplate = entity.IsTemplate ?? false,
            OwnerId = entity.OwnerId ?? Guid.Empty,
            Capabilities = ParseCapabilities(entity.Capabilities),
            ActionIds = actionIds,
            SkillIds = skillIds,
            KnowledgeIds = knowledgeIds,
            ToolIds = toolIds,
            CreatedOn = entity.CreatedOn ?? DateTime.UtcNow,
            ModifiedOn = entity.ModifiedOn ?? DateTime.UtcNow
        };
    }

    /// <inheritdoc />
    public async Task<bool> UserHasAccessAsync(
        Guid playbookId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        var url = $"{EntitySetName}({playbookId})?$select=sprk_ispublic,_ownerid_value";
        var response = await _httpClient.GetAsync(url, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
        response.EnsureSuccessStatusCode();

        var entity = await response.Content.ReadFromJsonAsync<PlaybookEntity>(JsonOptions, cancellationToken);
        if (entity == null) return false;

        // User has access if they own the playbook or it's public
        return entity.OwnerId == userId || (entity.IsPublic ?? false);
    }

    /// <inheritdoc />
    public Task<PlaybookValidationResult> ValidateAsync(
        SavePlaybookRequest request,
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            errors.Add("Name is required");
        }
        else if (request.Name.Length > 200)
        {
            errors.Add("Name cannot exceed 200 characters");
        }

        if (request.Description?.Length > 4000)
        {
            errors.Add("Description cannot exceed 4000 characters");
        }

        // Validate that at least one action or tool is specified
        var hasActions = request.ActionIds?.Length > 0;
        var hasTools = request.ToolIds?.Length > 0;
        if (!hasActions && !hasTools)
        {
            errors.Add("At least one action or tool must be specified");
        }

        var result = errors.Count == 0
            ? PlaybookValidationResult.Success()
            : PlaybookValidationResult.Failure(errors.ToArray());

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public async Task<PlaybookListResponse> ListUserPlaybooksAsync(
        Guid userId,
        PlaybookQueryParameters query,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        var pageSize = query.GetNormalizedPageSize();
        var skip = query.GetSkip();

        // Build OData filter for user-owned playbooks
        var filter = $"_ownerid_value eq {userId}";
        if (!string.IsNullOrWhiteSpace(query.NameFilter))
        {
            filter += $" and contains(sprk_name, '{EscapeODataString(query.NameFilter)}')";
        }
        // NOTE: OutputTypeId filter removed - output types are N:N relationship, not lookup
        // Filtering by output type would require a separate N:N query
        if (query.OutputTypeId.HasValue)
        {
            _logger.LogWarning("OutputTypeId filtering not supported - output types use N:N relationship");
        }

        return await ExecuteListQueryAsync(filter, query, pageSize, skip, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PlaybookListResponse> ListPublicPlaybooksAsync(
        PlaybookQueryParameters query,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        var pageSize = query.GetNormalizedPageSize();
        var skip = query.GetSkip();

        // Build OData filter for public playbooks
        var filter = "sprk_ispublic eq true";
        if (!string.IsNullOrWhiteSpace(query.NameFilter))
        {
            filter += $" and contains(sprk_name, '{EscapeODataString(query.NameFilter)}')";
        }
        // NOTE: OutputTypeId filter removed - output types are N:N relationship, not lookup
        // Filtering by output type would require a separate N:N query
        if (query.OutputTypeId.HasValue)
        {
            _logger.LogWarning("OutputTypeId filtering not supported - output types use N:N relationship");
        }

        return await ExecuteListQueryAsync(filter, query, pageSize, skip, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PlaybookResponse> GetByNameAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // NFR-08 system-level allow-listed: tenant scope = "system" (see class header).
        // The cache id is the playbook name itself.
        try
        {
            var cachedPlaybook = await _cache.GetAsync<PlaybookResponse>(
                SystemTenantSentinel, CacheResource, name, CacheVersion, ct: cancellationToken);
            if (cachedPlaybook != null)
            {
                _logger.LogDebug("[PLAYBOOK] Cache HIT for playbook name '{Name}'", name);
                return cachedPlaybook;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PLAYBOOK] Cache read failed for '{Name}'", name);
        }

        _logger.LogDebug("[PLAYBOOK] Cache MISS for playbook name '{Name}', querying Dataverse", name);

        await EnsureAuthenticatedAsync(cancellationToken);

        // Query by name - exact match, case-insensitive per Dataverse default
        // NOTE: OutputTypeId field removed - output types are N:N relationship, not lookup
        // NOTE: sprk_istemplate removed until Dataverse schema is updated (causes 400 if column doesn't exist)
        // NOTE: sprk_jps_matching_metadata added by chat-routing-redesign-r1 task 031/036 — required by FR-10/FR-12
        // NOTE: sprk_indexstatus / sprk_indexhash / sprk_lastindexedat added by chat-routing-redesign-r1
        //       task 034 follow-up (Gap 2) — required by FR-13 drift detection and Gap 5 hash-on-index
        var select = "sprk_analysisplaybookid,sprk_name,sprk_description,sprk_jps_matching_metadata,sprk_indexstatus,sprk_indexhash,sprk_lastindexedat,sprk_ispublic,_ownerid_value,createdon,modifiedon,sprk_playbookcapabilities";
        var filter = $"sprk_name eq '{EscapeODataString(name)}'";
        var url = $"{EntitySetName}?$select={select}&$filter={Uri.EscapeDataString(filter)}&$top=1";

        _logger.LogInformation("[PLAYBOOK] Querying Dataverse for playbook: {Name}", name);
        _logger.LogInformation("[PLAYBOOK] BaseAddress: {BaseAddress}", _httpClient.BaseAddress);
        _logger.LogInformation("[PLAYBOOK] Relative URL: {RelativeUrl}", url);
        _logger.LogInformation("[PLAYBOOK] Full URL will be: {FullUrl}", new Uri(_httpClient.BaseAddress!, url));

        var response = await _httpClient.GetAsync(url, cancellationToken);

        _logger.LogInformation("[PLAYBOOK] Query response: StatusCode={StatusCode}, ReasonPhrase={ReasonPhrase}",
            response.StatusCode, response.ReasonPhrase);

        // Log full response body on error to diagnose Dataverse issues
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError("[PLAYBOOK] Dataverse error response: {StatusCode} - {Body}", response.StatusCode, errorBody);
        }

        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<ODataCollectionResponse>(JsonOptions, cancellationToken);
        if (result?.Value == null || result.Value.Length == 0)
        {
            _logger.LogWarning("[PLAYBOOK] Playbook '{Name}' not found in Dataverse", name);
            throw PlaybookNotFoundException.ByName(name);
        }

        var entity = JsonSerializer.Deserialize<PlaybookEntity>(result.Value[0].GetRawText(), JsonOptions);
        if (entity == null)
        {
            throw PlaybookNotFoundException.ByName(name);
        }

        // Load N:N relationships
        var playbookId = entity.Id;
        _logger.LogInformation("[PLAYBOOK] Loading N:N relationships for playbook ID: {PlaybookId}", playbookId);

        var actionIds = await GetRelatedIdsAsync(playbookId, ActionRelationship, "sprk_analysisactions", "sprk_analysisactionid", cancellationToken);
        _logger.LogInformation("[PLAYBOOK] Loaded {Count} actions", actionIds.Length);

        var skillIds = await GetRelatedIdsAsync(playbookId, SkillRelationship, "sprk_analysisskills", "sprk_analysisskillid", cancellationToken);
        _logger.LogInformation("[PLAYBOOK] Loaded {Count} skills", skillIds.Length);

        var knowledgeIds = await GetRelatedIdsAsync(playbookId, KnowledgeRelationship, "sprk_analysisknowledges", "sprk_analysisknowledgeid", cancellationToken);
        _logger.LogInformation("[PLAYBOOK] Loaded {Count} knowledge sources", knowledgeIds.Length);

        var toolIds = await GetRelatedIdsAsync(playbookId, ToolRelationship, "sprk_analysistools", "sprk_analysistoolid", cancellationToken);
        _logger.LogInformation("[PLAYBOOK] Loaded {Count} tools", toolIds.Length);

        var playbook = new PlaybookResponse
        {
            Id = entity.Id,
            Name = entity.Name ?? string.Empty,
            Description = entity.Description,
            JpsMatchingMetadata = entity.JpsMatchingMetadata,
            IndexStatusCode = entity.IndexStatusCode ?? NotIndexedCode,
            IndexHash = entity.IndexHash,
            LastIndexedAt = entity.LastIndexedAt,
            OutputTypeId = entity.OutputTypeId,
            IsPublic = entity.IsPublic ?? false,
            IsTemplate = entity.IsTemplate ?? false,
            OwnerId = entity.OwnerId ?? Guid.Empty,
            Capabilities = ParseCapabilities(entity.Capabilities),
            ActionIds = actionIds,
            SkillIds = skillIds,
            KnowledgeIds = knowledgeIds,
            ToolIds = toolIds,
            CreatedOn = entity.CreatedOn ?? DateTime.UtcNow,
            ModifiedOn = entity.ModifiedOn ?? DateTime.UtcNow
        };

        // Cache result for 24 hours (playbooks are relatively stable).
        // NFR-08 system-level allow-listed: tenant scope = "system" (see class header).
        try
        {
            await _cache.SetAsync(
                SystemTenantSentinel, CacheResource, name, CacheVersion,
                playbook, TimeSpan.FromHours(24), ct: cancellationToken);
            _logger.LogDebug("[PLAYBOOK] Cached playbook '{Name}' for 24 hours", name);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PLAYBOOK] Failed to cache playbook '{Name}'", name);
        }

        _logger.LogInformation("[PLAYBOOK] Retrieved playbook '{Name}' (ID: {Id})", name, playbook.Id);
        return playbook;
    }

    // FR-P2-06 (task 035): ListAllActivePlaybooksAsync (FR-13 drift-scan enumerator) and
    // UpdateIndexStatusAsync (FR-13 index-state writer) were DELETED with the
    // playbook-embeddings index jobs — their only callers. The sprk_indexstatus /
    // sprk_indexhash / sprk_lastindexedat Dataverse columns remain (read-only surface).

    /// <summary>The columns a playbook LIST row carries (<see cref="MapToPlaybookSummary"/> reads exactly these).</summary>
    private const string ListSelect =
        "sprk_analysisplaybookid,sprk_name,sprk_description,sprk_ispublic,_ownerid_value,modifiedon,sprk_playbookcapabilities";

    /// <summary>
    /// The largest window one list query reads. Dataverse returns at most 5000 rows per response when no page size is
    /// requested, and it counts (<c>@odata.count</c>) at most 5000 — so a page beyond this window is simply empty.
    /// </summary>
    internal const int MaxListWindow = 5000;

    /// <summary>
    /// The ONE list query: the filtered, ordered collection with <c>$count=true</c>, reading rows up to the end of the
    /// requested page (<paramref name="windowEnd"/>, capped at <see cref="MaxListWindow"/>).
    /// </summary>
    /// <remarks>
    /// <para>Two forms Dataverse REFUSES, both verified read-only against dev 2026-10-06 (gate D-G6-1):
    /// <c>{set}/$count?$filter=…</c> answers 400 "Could not find a property named '…' on type 'Edm.Int32'" — the
    /// filter is applied to the count's integer result, not to the rows — and <c>$skip</c> answers 400 "Skip Clause is
    /// not supported in CRM". So the total comes from <c>@odata.count</c> on the collection itself, and the page is cut
    /// from the window by <see cref="ReadListPage"/>.</para>
    /// </remarks>
    internal static string BuildListQueryUrl(string filter, string orderBy, int windowEnd) =>
        $"{EntitySetName}?$select={ListSelect}&$filter={Uri.EscapeDataString(filter)}&$orderby={orderBy}" +
        $"&$top={Math.Clamp(windowEnd, 1, MaxListWindow)}&$count=true";

    /// <summary>
    /// Cuts the requested page out of a <see cref="BuildListQueryUrl"/> response: rows <paramref name="skip"/> to
    /// <paramref name="skip"/> + <paramref name="pageSize"/>, and the total from <c>@odata.count</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The response carries no <c>value</c> array or no <c>@odata.count</c> —
    /// never read as an empty list.</exception>
    internal static (PlaybookSummary[] Items, int TotalCount) ReadListPage(string json, int skip, int pageSize)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!root.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("The Dataverse playbook list response carries no 'value' array.");
        }

        if (!root.TryGetProperty("@odata.count", out var count) || count.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidOperationException("The Dataverse playbook list response carries no '@odata.count'.");
        }

        var items = rows.EnumerateArray()
            .Skip(Math.Max(0, skip))
            .Take(Math.Max(0, pageSize))
            .Select(MapToPlaybookSummary)
            .ToArray();

        return (items, count.GetInt32());
    }

    private async Task<PlaybookListResponse> ExecuteListQueryAsync(
        string filter,
        PlaybookQueryParameters query,
        int pageSize,
        int skip,
        CancellationToken cancellationToken)
    {
        var url = BuildListQueryUrl(filter, GetOrderByClause(query.SortBy, query.SortDescending), skip + pageSize);
        var response = await _httpClient.GetAsync(url, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            // Missing-entity tolerance (a fresh environment without the playbook table) is the ONE failure read as an
            // empty list. Every other failure — a refused query among them, which is what hid D-G6-1 for months —
            // propagates, so the route answers its own error contract and the cause is in the log.
            if (IsMissingEntityResponse(response.StatusCode, body))
            {
                _logger.LogWarning(
                    "[PLAYBOOK] Dataverse table '{EntitySet}' is not provisioned in this environment " +
                    "({StatusCode}). Returning empty playbook list.",
                    EntitySetName, response.StatusCode);
                return new PlaybookListResponse
                {
                    Items = [],
                    TotalCount = 0,
                    Page = query.Page,
                    PageSize = pageSize
                };
            }

            _logger.LogError(
                "[PLAYBOOK] Dataverse refused the playbook list query: {StatusCode} - {Body}",
                response.StatusCode, body.Length > 2000 ? body[..2000] : body);
            response.EnsureSuccessStatusCode();
        }

        var (items, totalCount) = ReadListPage(body, skip, pageSize);

        return new PlaybookListResponse
        {
            Items = items,
            TotalCount = totalCount,
            Page = query.Page,
            PageSize = pageSize
        };
    }

    /// <summary>
    /// Whether a non-success Dataverse response means the playbook TABLE does not exist in this environment — the one
    /// failure a list reads as "no results", so the chat pipeline and Daily Briefing degrade gracefully on fresh
    /// environments that lack the schema.
    /// </summary>
    /// <remarks>
    /// Only Dataverse's own answer for an unknown entity set counts: 404 with "Resource not found for the segment
    /// '<see cref="EntitySetName"/>'" (error 0x80060888, verified on dev 2026-10-06). A 400 is NEVER this: before
    /// D-G6-1's fix the predicate also accepted 400 "Could not find a property named …", which is how a refused count
    /// query turned every playbook list into an empty one with no error anywhere.
    /// </remarks>
    internal static bool IsMissingEntityResponse(System.Net.HttpStatusCode statusCode, string body) =>
        statusCode == System.Net.HttpStatusCode.NotFound
        && !string.IsNullOrEmpty(body)
        && body.Contains($"Resource not found for the segment '{EntitySetName}'", StringComparison.OrdinalIgnoreCase);

    private static PlaybookSummary MapToPlaybookSummary(JsonElement element)
    {
        return new PlaybookSummary
        {
            Id = element.TryGetProperty("sprk_analysisplaybookid", out var idProp) ? idProp.GetGuid() : Guid.Empty,
            Name = element.TryGetProperty("sprk_name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty,
            Description = element.TryGetProperty("sprk_description", out var descProp) ? descProp.GetString() : null,
            // NOTE: OutputTypeId always null - output types are N:N relationship, not lookup
            OutputTypeId = null,
            // A null column is "not set", never a throw: one row with an unset flag must not fail the whole list.
            IsPublic = element.TryGetProperty("sprk_ispublic", out var publicProp) && publicProp.ValueKind == JsonValueKind.True,
            IsTemplate = element.TryGetProperty("sprk_istemplate", out var templateProp) && templateProp.ValueKind == JsonValueKind.True,
            OwnerId = element.TryGetProperty("_ownerid_value", out var ownerProp) && ownerProp.ValueKind == JsonValueKind.String ? ownerProp.GetGuid() : Guid.Empty,
            ModifiedOn = element.TryGetProperty("modifiedon", out var modProp) && modProp.ValueKind == JsonValueKind.String ? modProp.GetDateTime() : DateTime.UtcNow
        };
    }

    private static string GetOrderByClause(string sortBy, bool descending)
    {
        // Map friendly names to Dataverse column names
        var column = sortBy.ToLowerInvariant() switch
        {
            "name" => "sprk_name",
            "createdon" => "createdon",
            "modifiedon" => "modifiedon",
            _ => "modifiedon"
        };

        return descending ? $"{column} desc" : column;
    }

    private static string EscapeODataString(string value)
    {
        // Escape single quotes for OData filter
        return value.Replace("'", "''");
    }

    /// <summary>
    /// Parse Dataverse multi-select choice field (sprk_playbookcapabilities) into capability strings.
    ///
    /// Dataverse returns multi-select picklists as comma-separated integer option values,
    /// e.g. "100000000,100000001,100000006". This maps them to <see cref="PlaybookCapabilities"/>
    /// string constants used by the tool resolution pipeline.
    /// </summary>
    private static string[] ParseCapabilities(string? rawCapabilities)
    {
        if (string.IsNullOrWhiteSpace(rawCapabilities))
            return [];

        var capabilities = new List<string>();
        foreach (var part in rawCapabilities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out var optionValue))
            {
                var capability = optionValue switch
                {
                    100000000 => PlaybookCapabilities.Search,
                    100000001 => PlaybookCapabilities.Analyze,
                    100000002 => PlaybookCapabilities.WriteBack,
                    100000003 => PlaybookCapabilities.Reanalyze,
                    100000004 => PlaybookCapabilities.SelectionRevise,
                    100000005 => PlaybookCapabilities.WebSearch,
                    100000006 => PlaybookCapabilities.Summarize,
                    _ => null
                };

                if (capability != null)
                    capabilities.Add(capability);
            }
        }

        return capabilities.ToArray();
    }

    /// <inheritdoc />
    public async Task<CanvasLayoutResponse?> GetCanvasLayoutAsync(
        Guid playbookId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        var url = $"{EntitySetName}({playbookId})?$select=sprk_canvaslayoutjson,modifiedon";
        var response = await _httpClient.GetAsync(url, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(content);
        var root = doc.RootElement;

        CanvasLayoutDto? layout = null;
        if (root.TryGetProperty("sprk_canvaslayoutjson", out var layoutProp) &&
            layoutProp.ValueKind != JsonValueKind.Null)
        {
            var layoutJson = layoutProp.GetString();
            if (!string.IsNullOrEmpty(layoutJson))
            {
                try
                {
                    layout = JsonSerializer.Deserialize<CanvasLayoutDto>(layoutJson, JsonOptions);
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Failed to deserialize canvas layout for playbook {PlaybookId}", playbookId);
                }
            }
        }

        DateTime? modifiedOn = null;
        if (root.TryGetProperty("modifiedon", out var modProp) &&
            modProp.ValueKind != JsonValueKind.Null)
        {
            modifiedOn = modProp.GetDateTime();
        }

        return new CanvasLayoutResponse
        {
            PlaybookId = playbookId,
            Layout = layout,
            ModifiedOn = modifiedOn
        };
    }

    /// <inheritdoc />
    public async Task<CanvasLayoutResponse> SaveCanvasLayoutAsync(
        Guid playbookId,
        CanvasLayoutDto layout,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        _logger.LogInformation("Saving canvas layout for playbook {PlaybookId}", playbookId);

        // Serialize the layout to JSON
        var layoutJson = JsonSerializer.Serialize(layout, JsonOptions);

        // Update the playbook's canvas layout field
        var payload = new Dictionary<string, object?>
        {
            ["sprk_canvaslayoutjson"] = layoutJson
        };

        var url = $"{EntitySetName}({playbookId})";
        var response = await _httpClient.PatchAsJsonAsync(url, payload, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();

        _logger.LogInformation("Saved canvas layout for playbook {PlaybookId}", playbookId);

        // Return the saved layout
        return new CanvasLayoutResponse
        {
            PlaybookId = playbookId,
            Layout = layout,
            ModifiedOn = DateTime.UtcNow
        };
    }

    /// <inheritdoc />
    public async Task<PlaybookListResponse> ListTemplatesAsync(
        PlaybookQueryParameters query,
        CancellationToken cancellationToken = default)
    {
        // NOTE: sprk_istemplate column doesn't exist in Dataverse yet
        // Return empty list until schema is updated to add the column
        // Original filter was: sprk_istemplate eq true
        _logger.LogWarning("ListTemplatesAsync called but sprk_istemplate column not in Dataverse schema - returning empty list");

        await Task.CompletedTask; // Suppress async warning

        return new PlaybookListResponse
        {
            Items = [],
            TotalCount = 0,
            Page = query.Page,
            PageSize = query.GetNormalizedPageSize()
        };
    }

    /// <inheritdoc />
    public async Task<PlaybookResponse> ClonePlaybookAsync(
        Guid sourcePlaybookId,
        Guid ownerSystemUserId,
        string? newName = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        _logger.LogInformation("Cloning playbook {SourceId} for systemuser {OwnerSystemUserId}", sourcePlaybookId, ownerSystemUserId);

        // Get the source playbook with all relationships
        var source = await GetPlaybookAsync(sourcePlaybookId, cancellationToken)
            ?? throw PlaybookNotFoundException.ById(sourcePlaybookId);

        // Generate name for clone
        var cloneName = newName ?? $"{source.Name} (Copy)";

        // Get canvas layout from source
        var canvasLayout = await GetCanvasLayoutAsync(sourcePlaybookId, cancellationToken);

        // Create the clone request
        var cloneRequest = new SavePlaybookRequest
        {
            Name = cloneName,
            Description = source.Description,
            OutputTypeId = source.OutputTypeId,
            IsPublic = false, // Clones are private by default
            IsTemplate = false, // Clones are not templates
            ActionIds = source.ActionIds,
            SkillIds = source.SkillIds,
            KnowledgeIds = source.KnowledgeIds,
            ToolIds = source.ToolIds
        };

        // Create the new playbook
        // The clone is the caller's own (same owner rule as a create — D-G6-2).
        var clonedPlaybook = await CreatePlaybookAsync(cloneRequest, ownerSystemUserId, cancellationToken);

        _logger.LogInformation("Created clone {CloneId} from source {SourceId}", clonedPlaybook.Id, sourcePlaybookId);

        // Copy canvas layout if present
        if (canvasLayout?.Layout != null)
        {
            await SaveCanvasLayoutAsync(clonedPlaybook.Id, canvasLayout.Layout, cancellationToken);
            _logger.LogInformation("Copied canvas layout to clone {CloneId}", clonedPlaybook.Id);
        }

        // Return the cloned playbook with updated data
        return await GetPlaybookAsync(clonedPlaybook.Id, cancellationToken)
            ?? throw new InvalidOperationException("Failed to retrieve cloned playbook");
    }

    #region Private Helper Methods

    private async Task AssociateRelationshipsAsync(
        Guid playbookId,
        SavePlaybookRequest request,
        CancellationToken cancellationToken)
    {
        // Associate actions
        if (request.ActionIds?.Length > 0)
        {
            foreach (var actionId in request.ActionIds)
            {
                await AssociateAsync(playbookId, ActionRelationship, "sprk_analysisactions", actionId, cancellationToken);
            }
        }

        // Associate skills
        if (request.SkillIds?.Length > 0)
        {
            foreach (var skillId in request.SkillIds)
            {
                await AssociateAsync(playbookId, SkillRelationship, "sprk_analysisskills", skillId, cancellationToken);
            }
        }

        // Associate knowledge
        if (request.KnowledgeIds?.Length > 0)
        {
            foreach (var knowledgeId in request.KnowledgeIds)
            {
                await AssociateAsync(playbookId, KnowledgeRelationship, "sprk_analysisknowledges", knowledgeId, cancellationToken);
            }
        }

        // Associate tools
        if (request.ToolIds?.Length > 0)
        {
            foreach (var toolId in request.ToolIds)
            {
                await AssociateAsync(playbookId, ToolRelationship, "sprk_analysistools", toolId, cancellationToken);
            }
        }
    }

    private async Task AssociateAsync(
        Guid playbookId,
        string relationshipName,
        string targetEntitySet,
        Guid targetId,
        CancellationToken cancellationToken)
    {
        var url = $"{EntitySetName}({playbookId})/{relationshipName}/$ref";
        var payload = new Dictionary<string, string>
        {
            ["@odata.id"] = $"{_apiUrl}/{targetEntitySet}({targetId})"
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync(url, payload, JsonOptions, cancellationToken);
            response.EnsureSuccessStatusCode();
            _logger.LogDebug("Associated {Relationship}: {PlaybookId} -> {TargetId}", relationshipName, playbookId, targetId);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            // Association may already exist - log and continue
            _logger.LogWarning("Association may already exist: {Relationship} {PlaybookId} -> {TargetId}", relationshipName, playbookId, targetId);
        }
    }

    private async Task ClearRelationshipsAsync(Guid playbookId, CancellationToken cancellationToken)
    {
        // Clear all N:N relationships for the playbook
        await ClearRelationshipAsync(playbookId, ActionRelationship, "sprk_analysisactions", "sprk_analysisactionid", cancellationToken);
        await ClearRelationshipAsync(playbookId, SkillRelationship, "sprk_analysisskills", "sprk_analysisskillid", cancellationToken);
        await ClearRelationshipAsync(playbookId, KnowledgeRelationship, "sprk_analysisknowledges", "sprk_analysisknowledgeid", cancellationToken);
        await ClearRelationshipAsync(playbookId, ToolRelationship, "sprk_analysistools", "sprk_analysistoolid", cancellationToken);
    }

    private async Task ClearRelationshipAsync(
        Guid playbookId,
        string relationshipName,
        string targetEntitySet,
        string targetIdField,
        CancellationToken cancellationToken)
    {
        // Get existing related IDs
        var existingIds = await GetRelatedIdsAsync(playbookId, relationshipName, targetEntitySet, targetIdField, cancellationToken);

        // Disassociate each
        foreach (var targetId in existingIds)
        {
            var url = $"{EntitySetName}({playbookId})/{relationshipName}({targetId})/$ref";
            try
            {
                var response = await _httpClient.DeleteAsync(url, cancellationToken);
                response.EnsureSuccessStatusCode();
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Failed to disassociate {Relationship}: {PlaybookId} -> {TargetId}", relationshipName, playbookId, targetId);
            }
        }
    }

    private async Task<Guid[]> GetRelatedIdsAsync(
        Guid playbookId,
        string relationshipName,
        string targetEntitySet,
        string targetIdField,
        CancellationToken cancellationToken)
    {
        var url = $"{EntitySetName}({playbookId})/{relationshipName}?$select={targetIdField}";

        _logger.LogInformation(
            "[N:N QUERY] Querying relationship '{Relationship}' for playbook {PlaybookId}",
            relationshipName, playbookId);
        _logger.LogInformation("[N:N QUERY] Full URL: {Url}", url);
        _logger.LogInformation("[N:N QUERY] Target field: {Field}", targetIdField);

        try
        {
            var response = await _httpClient.GetAsync(url, cancellationToken);

            _logger.LogInformation(
                "[N:N QUERY] Response status: {StatusCode} - {ReasonPhrase}",
                response.StatusCode, response.ReasonPhrase);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError(
                    "[N:N QUERY] Failed with status {StatusCode}. Response body: {Body}",
                    response.StatusCode, errorBody);
                return [];
            }

            var rawJson = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogInformation("[N:N QUERY] Raw JSON response: {Json}", rawJson);

            var result = System.Text.Json.JsonSerializer.Deserialize<ODataCollectionResponse>(rawJson, JsonOptions);
            if (result?.Value == null)
            {
                _logger.LogWarning("[N:N QUERY] Deserialized result is null or has no value array");
                return [];
            }

            _logger.LogInformation("[N:N QUERY] Found {Count} items in response", result.Value.Length);

            var ids = new List<Guid>();
            for (int i = 0; i < result.Value.Length; i++)
            {
                var item = result.Value[i];
                _logger.LogInformation("[N:N QUERY] Item {Index} raw JSON: {ItemJson}", i, item.GetRawText());

                if (item.TryGetProperty(targetIdField, out var idElement))
                {
                    var guid = idElement.GetGuid();
                    _logger.LogInformation("[N:N QUERY] Item {Index} - extracted {Field} = {Guid}", i, targetIdField, guid);
                    ids.Add(guid);
                }
                else
                {
                    _logger.LogWarning(
                        "[N:N QUERY] Item {Index} - property '{Field}' not found. Available properties: {Properties}",
                        i, targetIdField, string.Join(", ", item.EnumerateObject().Select(p => p.Name)));
                }
            }

            var validIds = ids.Where(id => id != Guid.Empty).ToArray();
            _logger.LogInformation(
                "[N:N QUERY] Returning {Count} valid GUIDs for relationship '{Relationship}'",
                validIds.Length, relationshipName);

            return validIds;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[N:N QUERY] Exception querying relationship '{Relationship}': {Message}", relationshipName, ex.Message);
            return [];
        }
    }

    #endregion

    #region Internal Types

    private class PlaybookEntity
    {
        [JsonPropertyName("sprk_analysisplaybookid")]
        public Guid Id { get; set; }

        [JsonPropertyName("sprk_name")]
        public string? Name { get; set; }

        [JsonPropertyName("sprk_description")]
        public string? Description { get; set; }

        /// <summary>
        /// Raw JSON content from the Dataverse <c>sprk_jps_matching_metadata</c> Memo column
        /// (chat-routing-redesign-r1 task 031). Consumed by the embedding composer (FR-10) and
        /// the indexing validation gate (FR-12).
        /// </summary>
        [JsonPropertyName("sprk_jps_matching_metadata")]
        public string? JpsMatchingMetadata { get; set; }

        /// <summary>
        /// Numeric option-set value for <c>sprk_indexstatus</c> (chat-routing-redesign-r1
        /// FR-13). Null when the playbook has never been indexed (mapped to NotIndexedCode).
        /// </summary>
        [JsonPropertyName("sprk_indexstatus")]
        public int? IndexStatusCode { get; set; }

        /// <summary>
        /// SHA-256 hex digest of the canonical embed-input string at last successful index
        /// time (chat-routing-redesign-r1 FR-13). Null until the playbook has been indexed.
        /// </summary>
        [JsonPropertyName("sprk_indexhash")]
        public string? IndexHash { get; set; }

        /// <summary>
        /// UTC timestamp of the most recent successful index operation (chat-routing-redesign-r1
        /// FR-13). Null until the playbook has been indexed.
        /// </summary>
        [JsonPropertyName("sprk_lastindexedat")]
        public DateTime? LastIndexedAt { get; set; }

        [JsonPropertyName("sprk_ispublic")]
        public bool? IsPublic { get; set; }

        [JsonPropertyName("sprk_istemplate")]
        public bool? IsTemplate { get; set; }

        [JsonPropertyName("_sprk_outputtypeid_value")]
        public Guid? OutputTypeId { get; set; }

        [JsonPropertyName("_ownerid_value")]
        public Guid? OwnerId { get; set; }

        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; }

        [JsonPropertyName("modifiedon")]
        public DateTime? ModifiedOn { get; set; }

        /// <summary>
        /// Multi-select choice field (sprk_playbookcapabilities global option set).
        /// Dataverse Web API returns multi-select picklists as a comma-separated string
        /// of integer option values, e.g. "100000000,100000001,100000006".
        /// </summary>
        [JsonPropertyName("sprk_playbookcapabilities")]
        public string? Capabilities { get; set; }
    }

    private class ODataCollectionResponse
    {
        [JsonPropertyName("value")]
        public JsonElement[]? Value { get; set; }

        [JsonPropertyName("@odata.nextLink")]
        public string? NextLink { get; set; }
    }

    #endregion
}
