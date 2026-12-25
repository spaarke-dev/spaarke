using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;

namespace Sprk.Bff.Api.Services.Ai.Chat;

/// <summary>
/// Resolves the analysis-scoped SprkChat context for a given <c>analysisId</c>.
///
/// Resolution steps (R2-020 — replaces the stub from R1):
///   1. Check Redis cache (ADR-009 — see <see cref="BuildCacheKey"/>).
///   2. On cache miss: read the <c>sprk_analysis</c> record (app-only, ids only) and the related
///      <c>sprk_analysisplaybook</c>.
///   3. Map <c>sprk_playbookcapabilities</c> integers to <see cref="InlineActionInfo"/>
///      using the static <see cref="CapabilityToActionMap"/> dictionary.
///   4. Resolve commands via <see cref="DynamicCommandResolver"/>.
///   5. Build <see cref="AnalysisChatContextResponse"/> and store in Redis with a
///      30-minute absolute TTL before returning.
///
/// Authorization is NOT decided here: the only route that calls this resolver
/// (<c>GET /api/ai/chat/context-mappings/analysis/{analysisId:guid}</c>) runs the analysis-read rule first
/// (GitHub #4309). The resolver reads no record named by the optional host context: the host entity TYPE only
/// selects the command catalog, and <see cref="AnalysisContextInfo.MatterType"/> /
/// <see cref="AnalysisContextInfo.PracticeArea"/> are always null.
///
/// Caching (ADR-009, ADR-014): Redis-first with 30-minute absolute TTL, keyed by tenant, analysis id and the
/// normalized host entity type (the cached command catalog depends on it).
///
/// Lifetime: Scoped — depends on <see cref="IGenericEntityService"/> (singleton).
/// Scoped limits per-request visibility and aligns with ChatContextMappingService lifetime.
/// </summary>
public class AnalysisChatContextResolver
{
    /// <summary>Absolute TTL for analysis context cache entries (ADR-009).</summary>
    internal static readonly TimeSpan ContextCacheTtl = TimeSpan.FromMinutes(30);

    /// <summary>Tenant-cache resource name for analysis-context payloads (FR-05).</summary>
    internal const string CacheResource = "analysis-chat-context";

    /// <summary>
    /// Tenant-cache schema version for analysis-context payloads. v2 (GitHub #4309): the cache id carries the host
    /// entity type, so v1 entries (keyed by analysis id alone) are never read again and expire through their TTL.
    /// </summary>
    internal const int CacheVersion = 2;

    /// <summary>Legacy alias retained for tests that referenced the pre-FR-05 prefix constant.</summary>
    internal const string CacheKeyPrefix = "tenant:";

    /// <summary>
    /// The cache-id component for a request with no host entity type. A present entity type is written as
    /// <see cref="EntityTypeTokenPrefix"/> followed by its value, so no entity type can produce this token.
    /// </summary>
    internal const string NoEntityTypeToken = "-";

    /// <summary>The prefix of the cache-id component for a present host entity type.</summary>
    internal const string EntityTypeTokenPrefix = "t=";

    /// <summary>
    /// The inline actions of an analysis with no playbook: every capability. The route also returns them when it
    /// withholds a playbook the caller may not use, so the two responses cannot be told apart (GitHub #4309).
    /// </summary>
    internal static IReadOnlyList<InlineActionInfo> DefaultInlineActions => CapabilityToActionMap.Values.ToList();

    /// <summary>
    /// The <c>sprk_analysis</c> columns the resolver reads (live spaarkedev1 metadata, 2026-12-15): the playbook lookup
    /// (to <c>sprk_analysisplaybook</c>), the source document lookup (to <c>sprk_document</c>) and the SPE container id.
    /// There is no string analysis-type column, so <see cref="AnalysisContextInfo.AnalysisType"/> is always null.
    /// </summary>
    internal static readonly string[] AnalysisContextColumns = ["sprk_playbook", "sprk_documentid", "sprk_containerid"];

    /// <summary>
    /// The tenant-cache <c>id</c> component: <c>{analysisId}:t={entityType}</c>, where the entity type is the SAME
    /// normalized value (<see cref="EntityTypeNormalizer"/>) the command catalog is built from, or
    /// <c>{analysisId}:-</c> (<see cref="NoEntityTypeToken"/>) when there is none. The cached response carries the
    /// host-entity command catalog, so a response built for one entity type is never served for another, and no entity
    /// type collides with "no host context".
    /// </summary>
    internal static string BuildCacheId(string analysisId, string? entityType)
    {
        var normalized = EntityTypeNormalizer.Normalize(entityType);
        return string.IsNullOrWhiteSpace(normalized)
            ? $"{analysisId}:{NoEntityTypeToken}"
            : $"{analysisId}:{EntityTypeTokenPrefix}{normalized}";
    }

    /// <summary>
    /// Reproduces the on-wire cache key produced by <see cref="ITenantCache"/> for legacy
    /// test consumers. Format: <c>tenant:{tenantId}:analysis-chat-context:{analysisId}:{t=entityType|-}:v2</c>.
    /// </summary>
    internal static string BuildCacheKey(string tenantId, string analysisId, string? entityType = null)
        => $"tenant:{tenantId}:{CacheResource}:{BuildCacheId(analysisId, entityType)}:v{CacheVersion}";

    /// <summary>
    /// Static mapping from <c>sprk_playbookcapabilities</c> Dataverse option set integer values
    /// to <see cref="InlineActionInfo"/> descriptors.
    ///
    /// Values sourced from the Dataverse global choice definition for <c>sprk_playbookcapabilities</c>:
    ///   100000000 = search
    ///   100000001 = analyze
    ///   100000002 = write_back
    ///   100000003 = reanalyze
    ///   100000004 = selection_revise  ← diff-type (opens DiffReviewPanel)
    ///   100000005 = web_search
    ///   100000006 = summarize
    ///
    /// This mapping is intentionally static (hardcoded) per spec and ADR-013 — capability
    /// definitions live in code, not in Dataverse, so they are version-controlled and
    /// do not require a schema query.
    /// </summary>
    internal static readonly IReadOnlyDictionary<int, InlineActionInfo> CapabilityToActionMap =
        new Dictionary<int, InlineActionInfo>
        {
            [100000000] = new InlineActionInfo(
                PlaybookCapabilities.Search,
                "Search",
                "chat",
                "Search knowledge sources"),
            [100000001] = new InlineActionInfo(
                PlaybookCapabilities.Analyze,
                "Analyze",
                "chat",
                "Analyze with AI"),
            [100000002] = new InlineActionInfo(
                PlaybookCapabilities.WriteBack,
                "Write Back",
                "chat",
                "Write AI content to document"),
            [100000003] = new InlineActionInfo(
                PlaybookCapabilities.Reanalyze,
                "Re-Analyze",
                "chat",
                "Re-run analysis"),
            [100000004] = new InlineActionInfo(
                PlaybookCapabilities.SelectionRevise,
                "Revise Selection",
                "diff",
                "Revise selected text and show diff"),
            [100000005] = new InlineActionInfo(
                PlaybookCapabilities.WebSearch,
                "Web Search",
                "chat",
                "Search the web"),
            [100000006] = new InlineActionInfo(
                PlaybookCapabilities.Summarize,
                "Summarize",
                "chat",
                "Summarize content"),
        };

    /// <summary>
    /// The playbook name the response carries when the analysis has no playbook, or when the caller may not use the
    /// analysis's playbook (GitHub #4309: the handler then withholds the playbook's identity).
    /// </summary>
    internal const string DefaultPlaybookName = "Default Analysis Playbook";

    private readonly IGenericEntityService _entityService;
    private readonly ITenantCache _cache;
    private readonly ILogger<AnalysisChatContextResolver> _logger;

    public AnalysisChatContextResolver(
        IGenericEntityService entityService,
        ITenantCache cache,
        ILogger<AnalysisChatContextResolver> logger)
    {
        _entityService = entityService;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the full analysis chat context for the given analysis record ID.
    ///
    /// Checks Redis first (ADR-009). On cache miss, resolves from Dataverse,
    /// caches the result with a 30-minute absolute TTL, and returns.
    /// Returns <c>null</c> when the analysis record cannot be found or resolution fails.
    /// </summary>
    /// <param name="analysisId">The <c>sprk_analysis</c> record ID (GUID string).</param>
    /// <param name="tenantId">Tenant ID for cache key scoping (ADR-014).</param>
    /// <param name="hostContext">Optional host context for entity-scoped queries (ADR-013).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Resolved context response, or <c>null</c> on resolution failure.</returns>
    public async Task<AnalysisChatContextResponse?> ResolveAsync(
        string analysisId,
        string tenantId,
        ChatHostContext? hostContext = null,
        CancellationToken ct = default)
    {
        // Hot path: Redis cache (ADR-009 — Redis first). Tenant-scoped via ITenantCache (FR-05); the id carries the
        // host entity type because the cached command catalog depends on it (GitHub #4309).
        var cacheId = BuildCacheId(analysisId, hostContext?.EntityType);
        try
        {
            var cached = await _cache.GetAsync<AnalysisChatContextResponse>(
                tenantId, CacheResource, cacheId, CacheVersion, ct: ct);
            if (cached is not null)
            {
                _logger.LogDebug(
                    "Cache HIT for analysis context (tenant={TenantId}, analysis={AnalysisId})",
                    tenantId, analysisId);
                return cached;
            }
        }
        catch (Exception ex)
        {
            // Redis failure should not block context resolution — degrade gracefully
            _logger.LogWarning(ex,
                "Redis cache read failed for analysis context (tenant={TenantId}, analysis={AnalysisId}); falling through to Dataverse",
                tenantId, analysisId);
        }

        // Cold path: resolve from Dataverse
        _logger.LogDebug(
            "Cache MISS for analysis context (tenant={TenantId}, analysis={AnalysisId}) — resolving from Dataverse",
            tenantId, analysisId);

        var response = await ResolveFromDataverseAsync(analysisId, tenantId, hostContext, ct);
        if (response is null)
        {
            return null;
        }

        // Cache the result with a 30-minute absolute TTL (ADR-009)
        await CacheContextAsync(tenantId, analysisId, cacheId, response, ct);

        return response;
    }

    /// <summary>
    /// Queries Dataverse for the <c>sprk_analysis</c> record and its playbook
    /// to build the full <see cref="AnalysisChatContextResponse"/>.
    ///
    /// Resolution pipeline (R2-020; GitHub #4309):
    ///   Step 1: Query <c>sprk_analysis</c> (<see cref="AnalysisContextColumns"/>) → playbook lookup, source document, container
    ///   Step 2: Query <c>sprk_analysisplaybook</c> → get capabilities, name, description
    ///   Step 3: (removed, GitHub #4309) — no record named by the host context is read; MatterType and PracticeArea are null
    ///   Step 4: Resolve dynamic command catalog via DynamicCommandResolver (host entity TYPE only)
    ///   Step 5: Assemble the full AnalysisChatContextResponse
    /// </summary>
    private async Task<AnalysisChatContextResponse?> ResolveFromDataverseAsync(
        string analysisId,
        string tenantId,
        ChatHostContext? hostContext,
        CancellationToken ct)
    {
        try
        {
            // ADR-015: Log only entity type, record ID, and cache metadata — NOT entity field values
            _logger.LogInformation(
                "Resolving analysis context from Dataverse (analysis={AnalysisId}, tenant={TenantId})",
                analysisId, tenantId);

            // =================================================================
            // Step 1: Query sprk_analysis (the id the route names) for the playbook lookup
            // =================================================================
            if (!Guid.TryParse(analysisId, out var analysisGuid))
            {
                _logger.LogWarning(
                    "Invalid analysisId format (not a GUID): {AnalysisId}", analysisId);
                return null;
            }

            Entity analysis;
            try
            {
                analysis = await _entityService.RetrieveAsync(
                    AnalysisAuthorizationFilter.AnalysisEntityLogicalName,
                    analysisGuid,
                    AnalysisContextColumns,
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to retrieve sprk_analysis record {AnalysisId}", analysisId);
                return null;
            }

            // sprk_playbook → sprk_analysisplaybook; sprk_documentid → sprk_document; sprk_containerid is a string.
            // sprk_analysis has no string analysis-type column, so AnalysisType stays null.
            var playbookRef = analysis.GetAttributeValue<EntityReference>("sprk_playbook");
            string? analysisType = null;
            var sourceFileRef = analysis.GetAttributeValue<EntityReference>("sprk_documentid");
            var sourceContainerId = analysis.GetAttributeValue<string>("sprk_containerid");

            // =================================================================
            // Step 2: Query sprk_analysisplaybook for capabilities and metadata
            // =================================================================
            string playbookId = string.Empty;
            string playbookName = DefaultPlaybookName;
            string? playbookDescription = null;
            var inlineActions = new List<InlineActionInfo>();

            if (playbookRef is not null)
            {
                playbookId = playbookRef.Id.ToString();

                try
                {
                    var playbook = await _entityService.RetrieveAsync(
                        "sprk_analysisplaybook",
                        playbookRef.Id,
                        new[]
                        {
                            "sprk_name",
                            "sprk_description",
                            "sprk_playbookcapabilities",
                            "sprk_recordtype",
                            "sprk_entitytype",
                            "sprk_tags",
                        },
                        ct);

                    playbookName = playbook.GetAttributeValue<string>("sprk_name") ?? playbookName;
                    playbookDescription = playbook.GetAttributeValue<string>("sprk_description");

                    // Map playbook capabilities (multi-select option set) to InlineActionInfo
                    inlineActions = MapCapabilitiesToActions(playbook);

                    _logger.LogInformation(
                        "Resolved playbook for analysis {AnalysisId}: playbookId={PlaybookId}, capabilities={CapabilityCount}",
                        analysisId, playbookId, inlineActions.Count);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to retrieve playbook {PlaybookId} for analysis {AnalysisId}; using defaults",
                        playbookId, analysisId);
                }
            }
            else
            {
                _logger.LogInformation(
                    "Analysis {AnalysisId} has no playbook reference; using defaults with all capabilities",
                    analysisId);
                // No playbook reference — fall back to all capabilities (stub-compatible behaviour)
                inlineActions = DefaultInlineActions.ToList();
            }

            // =================================================================
            // Step 3 (removed, GitHub #4309): the record the optional host context names is NOT read. It was read
            // app-only and unchecked, and its fields reached a response cached for every caller of the analysis.
            // =================================================================
            string? matterType = null;
            string? practiceArea = null;

            // =================================================================
            // Step 4: Resolve dynamic command catalog
            // =================================================================
            IReadOnlyList<CommandEntry>? commands = null;

            try
            {
                var commandResolver = new DynamicCommandResolver(
                    _entityService,
                    _cache,
                    _logger as ILogger<DynamicCommandResolver>
                    ?? LoggerFactory.Create(b => { }).CreateLogger<DynamicCommandResolver>());

                commands = await commandResolver.ResolveCommandsAsync(tenantId, hostContext, ct);

                _logger.LogDebug(
                    "Resolved {CommandCount} commands for analysis {AnalysisId}",
                    commands.Count, analysisId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to resolve commands for analysis {AnalysisId}; command catalog will be empty",
                    analysisId);
            }

            // =================================================================
            // Step 5: Assemble the full response
            // =================================================================
            var analysisContext = new AnalysisContextInfo(
                AnalysisId: analysisId,
                AnalysisType: analysisType,
                MatterType: matterType,
                PracticeArea: practiceArea,
                SourceFileId: sourceFileRef?.Id.ToString(),
                SourceContainerId: sourceContainerId);

            var response = new AnalysisChatContextResponse(
                DefaultPlaybookId: playbookId,
                DefaultPlaybookName: playbookName,
                AvailablePlaybooks: playbookRef is not null
                    ? [new AnalysisPlaybookInfo(playbookId, playbookName, playbookDescription)]
                    : [],
                InlineActions: inlineActions,
                KnowledgeSources: [],
                AnalysisContext: analysisContext,
                Commands: commands);

            _logger.LogInformation(
                "Analysis context resolved for {AnalysisId}: playbookId={PlaybookId}, actions={ActionCount}, commands={CommandCount}",
                analysisId, playbookId, inlineActions.Count,
                commands?.Count ?? 0);

            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to resolve analysis context from Dataverse for {AnalysisId}",
                analysisId);
            return null;
        }
    }

    // =========================================================================
    // Private: Capability Mapping
    // =========================================================================

    /// <summary>
    /// Maps the <c>sprk_playbookcapabilities</c> multi-select option set on a playbook
    /// entity to a list of <see cref="InlineActionInfo"/> descriptors.
    ///
    /// Handles two runtime shapes for the option set:
    ///   - <see cref="OptionSetValueCollection"/> (SDK typed query)
    ///   - <c>string</c> (comma-delimited integers from OData JSON)
    /// </summary>
    private static List<InlineActionInfo> MapCapabilitiesToActions(Entity playbookEntity)
    {
        var actions = new List<InlineActionInfo>();
        var capabilityValues = ExtractCapabilityValues(playbookEntity, "sprk_playbookcapabilities");

        foreach (var capValue in capabilityValues)
        {
            if (CapabilityToActionMap.TryGetValue(capValue, out var action))
            {
                actions.Add(action);
            }
        }

        return actions;
    }

    /// <summary>
    /// Extracts integer values from a multi-select option set attribute.
    ///
    /// Handles two runtime shapes:
    ///   - <see cref="OptionSetValueCollection"/> (SDK typed query)
    ///   - <c>string</c> (comma-delimited integers from OData JSON)
    /// </summary>
    private static IReadOnlyList<int> ExtractCapabilityValues(Entity entity, string attributeName)
    {
        if (!entity.Contains(attributeName))
        {
            return [];
        }

        var raw = entity[attributeName];

        // SDK typed: OptionSetValueCollection
        if (raw is OptionSetValueCollection collection)
        {
            return collection.Select(osv => osv.Value).ToList();
        }

        // OData fallback: comma-delimited string (e.g., "100000000,100000002,100000004")
        if (raw is string csvString && !string.IsNullOrWhiteSpace(csvString))
        {
            var values = new List<int>();
            foreach (var part in csvString.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out var intVal))
                {
                    values.Add(intVal);
                }
            }
            return values;
        }

        return [];
    }

    // =========================================================================
    // Private: Caching
    // =========================================================================

    /// <summary>
    /// Serialises the context response to JSON and stores it in Redis with a 30-minute
    /// absolute TTL (ADR-009 — no sliding expiration to prevent stale data accumulation).
    /// Tenant-scoped via <see cref="ITenantCache"/> per FR-05.
    /// </summary>
    private async Task CacheContextAsync(
        string tenantId,
        string analysisId,
        string cacheId,
        AnalysisChatContextResponse response,
        CancellationToken ct)
    {
        try
        {
            await _cache.SetAsync(
                tenantId,
                CacheResource,
                cacheId,
                CacheVersion,
                response,
                ContextCacheTtl,
                ct: ct);
        }
        catch (Exception ex)
        {
            // Redis failure should not block context resolution — degrade gracefully
            _logger.LogWarning(ex,
                "Redis cache write failed for analysis context (tenant={TenantId}, analysis={AnalysisId}); result will not be cached",
                tenantId, analysisId);
        }
    }
}
