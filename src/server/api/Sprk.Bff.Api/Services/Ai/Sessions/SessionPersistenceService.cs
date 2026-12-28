using System.Diagnostics;
using Microsoft.Azure.Cosmos;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Telemetry;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>
/// Redis + Cosmos DB write-through persistence for AI chat sessions (ADR-015 Tier 3, decision D-06).
///
/// Storage Tiers:
///   - Hot:  Redis via <see cref="IDistributedCache"/> — 24-hour sliding TTL. Key: <c>sessions:{tenantId}:{sessionId}</c>.
///   - Warm: Cosmos DB <c>sessions</c> container, partition key <c>/tenantId</c> — 90-day retention.
///
/// Write-through semantics:
///   1. Read the current session document from Redis (or an empty shell if new).
///   2. Append the message, update LastActivity.
///   3. Write updated document to Redis (non-blocking on failure).
///   4. Upsert into Cosmos DB (fire-and-forget background task; non-blocking on failure) — EXCEPT
///      <see cref="PersistSessionAsync"/> with <c>awaitCosmosWrite: true</c> (FR-D2, task 030),
///      which CONFIRMS the Cosmos write before returning. Reserved for a session's first message
///      (<c>messages[0]</c>) so the transcript survives a Redis eviction; every other write stays
///      fire-and-forget (NFR-03 — no latency regression on turns 2+).
///
/// Failure policy: either store failing is caught, logged at Warning, and swallowed — EXCEPT the
/// confirmed-write branch above, where a Cosmos failure still does not throw (logged at Warning)
/// but the caller now observes the completed (failed-and-swallowed) attempt before proceeding,
/// rather than a detached background task.
/// The SSE streaming pipeline is never blocked by a persistence failure.
///
/// Tenant isolation: all keys and Cosmos partition values are scoped by tenantId (ADR-015, NFR-09).
/// GDPR: <see cref="DeleteSessionAsync"/> removes data from both stores (Art. 17).
///
/// Lifetime: Scoped — one instance per HTTP request. CosmosClient is singleton (injected).
/// </summary>
public class SessionPersistenceService : ISessionPersistenceService
{
    /// <summary>Redis sliding TTL for hot session cache (NFR-07: 24-hour idle expiry, ADR-009).</summary>
    internal static readonly TimeSpan RedisTtl = TimeSpan.FromHours(24);

    /// <summary>
    /// Tenant-cache resource name for warm-tier StoredSession payloads (FR-05).
    /// Distinct from <see cref="ChatSessionManager.CacheResource"/> ("session") because
    /// SessionPersistenceService is the Cosmos-warm-tier write-through path (full
    /// <see cref="StoredSession"/> shape) vs ChatSessionManager's hot-tier
    /// <see cref="ChatSession"/> shape.
    /// </summary>
    internal const string CacheResource = "stored-session";

    /// <summary>Tenant-cache schema version for StoredSession payloads.</summary>
    internal const int CacheVersion = 1;

    /// <summary>
    /// Reproduces the on-wire cache key produced by <see cref="ITenantCache"/> for legacy
    /// test consumers that asserted on the raw Redis key shape pre-FR-05.
    /// Format: <c>tenant:{tenantId}:stored-session:{sessionId}:v1</c>.
    /// </summary>
    internal static string BuildRedisKey(string tenantId, string sessionId)
        => $"tenant:{tenantId}:{CacheResource}:{sessionId}:v{CacheVersion}";

    /// <summary>Cosmos DB container name (ADR-015 Tier 3 container mapping).</summary>
    private const string ContainerName = "sessions";

    private readonly ITenantCache _cache;
    private readonly CosmosClient _cosmosClient;
    private readonly string _databaseName;
    private readonly ILogger<SessionPersistenceService> _logger;
    private readonly IContextEventEmitter _contextEventEmitter;

    public SessionPersistenceService(
        ITenantCache cache,
        CosmosClient cosmosClient,
        IConfiguration configuration,
        ILogger<SessionPersistenceService> logger,
        IContextEventEmitter contextEventEmitter)
    {
        _cache = cache;
        _cosmosClient = cosmosClient;
        _databaseName = configuration["CosmosPersistence:DatabaseName"]
            ?? throw new InvalidOperationException("CosmosPersistence:DatabaseName is not configured.");
        _logger = logger;
        _contextEventEmitter = contextEventEmitter ?? throw new ArgumentNullException(nameof(contextEventEmitter));
    }

    // =========================================================================
    // ISessionPersistenceService
    // =========================================================================

    /// <inheritdoc/>
    public async Task PersistMessageAsync(
        string tenantId,
        string sessionId,
        SessionMessage message,
        CancellationToken ct = default)
    {
        // Load existing session from Redis (or initialise an empty document)
        var session = await LoadFromRedisAsync(tenantId, sessionId, ct)
            ?? CreateEmptySession(tenantId, sessionId);

        session.Messages.Add(message);
        session.LastActivity = DateTimeOffset.UtcNow;

        // Write to Redis (hot tier) — non-blocking on failure
        await WriteToRedisAsync(tenantId, sessionId, session, ct);

        // Upsert to Cosmos DB (warm tier) — fire-and-forget, non-blocking on failure
        // We do NOT pass the request CancellationToken to the background task because
        // the HTTP request may complete (or be cancelled) before the Cosmos write finishes.
        _ = UpsertToCosmosAsync(session, CancellationToken.None);
    }

    /// <inheritdoc/>
    public Task<StoredSession?> LoadSessionAsync(
        string tenantId,
        string sessionId,
        CancellationToken ct = default) =>
        ReadStoredSessionAsync(tenantId, sessionId, reportReadFaults: false, ct);

    /// <inheritdoc/>
    public Task<StoredSession?> LoadSessionReportingFaultsAsync(
        string tenantId,
        string sessionId,
        CancellationToken ct = default) =>
        ReadStoredSessionAsync(tenantId, sessionId, reportReadFaults: true, ct);

    private async Task<StoredSession?> ReadStoredSessionAsync(
        string tenantId,
        string sessionId,
        bool reportReadFaults,
        CancellationToken ct)
    {
        // Hot path: Redis
        var cached = await LoadFromRedisAsync(tenantId, sessionId, ct);
        if (cached is not null)
        {
            _logger.LogDebug(
                "SessionPersistenceService: Redis HIT for session {SessionId} (tenant={TenantId})",
                sessionId, tenantId);
            return cached;
        }

        // Warm path: Cosmos DB fallback
        _logger.LogDebug(
            "SessionPersistenceService: Redis MISS for session {SessionId} — loading from Cosmos DB (tenant={TenantId})",
            sessionId, tenantId);

        var fromCosmos = await LoadFromCosmosAsync(tenantId, sessionId, ct, reportReadFaults);
        if (fromCosmos is null)
        {
            return null;
        }

        // Re-warm Redis so subsequent requests hit the hot path
        await WriteToRedisAsync(tenantId, sessionId, fromCosmos, ct);
        return fromCosmos;
    }

    /// <inheritdoc/>
    public async Task PersistSummaryAsync(
        string tenantId,
        string sessionId,
        SessionSummary summary,
        CancellationToken ct = default)
    {
        // Load existing session from Redis (or Cosmos on cache miss)
        var session = await LoadFromRedisAsync(tenantId, sessionId, ct)
            ?? await LoadFromCosmosAsync(tenantId, sessionId, ct)
            ?? CreateEmptySession(tenantId, sessionId);

        // Write the structured summary alongside the verbatim messages (never remove messages).
        session.Summary = summary;
        session.LastActivity = DateTimeOffset.UtcNow;

        // Write updated document to Redis (hot tier) — non-blocking on failure
        await WriteToRedisAsync(tenantId, sessionId, session, ct);

        // Upsert to Cosmos DB (warm tier) — fire-and-forget, non-blocking on failure.
        // We do NOT pass the request CancellationToken because the HTTP request may have
        // completed (or been cancelled) before the Cosmos write finishes (same pattern as
        // PersistMessageAsync — ADR-015 D-06).
        _ = UpsertToCosmosAsync(session, CancellationToken.None);
    }

    /// <inheritdoc/>
    public async Task DeleteSessionAsync(
        string tenantId,
        string sessionId,
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "SessionPersistenceService: Deleting session {SessionId} from both stores (tenant={TenantId})",
            sessionId, tenantId);

        // Delete from Redis (tenant-scoped via ITenantCache per FR-05)
        try
        {
            await _cache.RemoveAsync(tenantId, CacheResource, sessionId, CacheVersion, ct: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Redis delete failed for session {SessionId} (tenant={TenantId}) — continuing",
                sessionId, tenantId);
        }

        // Delete from Cosmos DB (GDPR Art. 17 erasure)
        try
        {
            var container = GetContainer();
            await container.DeleteItemAsync<StoredSession>(
                id: sessionId,
                partitionKey: new PartitionKey(tenantId),
                cancellationToken: ct);
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Already gone — idempotent delete is safe
            _logger.LogDebug(
                "SessionPersistenceService: Cosmos delete skipped — session {SessionId} not found (tenant={TenantId})",
                sessionId, tenantId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Cosmos delete failed for session {SessionId} (tenant={TenantId}) — continuing",
                sessionId, tenantId);
        }
    }

    /// <inheritdoc/>
    public async Task PersistSessionAsync(StoredSession session, CancellationToken ct = default, bool awaitCosmosWrite = false)
    {
        // Write to Redis (hot tier) — non-blocking on failure
        await WriteToRedisAsync(session.TenantId, session.SessionId, session, ct);

        // Upsert to Cosmos DB (warm tier).
        //
        // FR-D2 (task 030): the caller (ChatSessionManager, for messages[0] ONLY) may request a
        // CONFIRMED write via awaitCosmosWrite — this method then does not return until the Cosmos
        // upsert completes, so the transcript + title seed survive a Redis eviction that happens
        // moments after the HTTP response finishes. Every other call keeps the original D-06
        // fire-and-forget contract (awaitCosmosWrite defaults to false) — turns 2+ are NOT slowed
        // down (NFR-03). Either branch still passes CancellationToken.None (not `ct`) to the Cosmos
        // call itself — a client mid-request disconnect must not abort a write whose whole purpose
        // is to outlive the request; only the AWAIT boundary changes between the two branches.
        if (awaitCosmosWrite)
        {
            await UpsertToCosmosAsync(session, CancellationToken.None);
        }
        else
        {
            _ = UpsertToCosmosAsync(session, CancellationToken.None);
        }
    }

    // =========================================================================
    // SaveTabsAsync (NFR-09 — task 065)
    // =========================================================================
    //
    // PLACEMENT JUSTIFICATION (CLAUDE.md §10 BFF Hygiene + ADR-013):
    //   - In-process extension of the existing AI session persistence pipeline.
    //   - NO new DI feature module (registration handled by existing AiPersistenceModule
    //     via the ISessionPersistenceService interface — ADR-010).
    //   - NO new service, NO new NuGet packages.
    //   - Reuses the same Redis-hot + Cosmos-warm write-through pattern as PersistMessageAsync
    //     and PersistSummaryAsync (D-06). Latency profile is identical to existing methods.
    //   - Additive Cosmos schema change (StoredSession.Tabs + ActiveTabId) — backwards
    //     compatible with older documents (ADR-015 partition key /tenantId unchanged).
    //   - All four BFF decision criteria from ADR-013 answer "BFF" → stays here.

    /// <inheritdoc/>
    public async Task<bool> SaveTabsAsync(
        string sessionId,
        string tenantId,
        IReadOnlyList<StoredWorkspaceTab> tabs,
        string? activeTabId,
        CancellationToken cancellationToken = default)
    {
        // Load existing session: try Redis first, fall back to Cosmos. Mirrors LoadSessionAsync
        // but without re-warming Redis (we'll write the full session back below anyway).
        var session = await LoadFromRedisAsync(tenantId, sessionId, cancellationToken)
            ?? await LoadFromCosmosAsync(tenantId, sessionId, cancellationToken);

        if (session is null)
        {
            _logger.LogDebug(
                "SessionPersistenceService.SaveTabsAsync: session {SessionId} not found (tenant={TenantId}) — returning false",
                sessionId, tenantId);
            return false;
        }

        // Mutate only tab-related fields + LastActivity. All other state (Messages, WidgetStates,
        // Summary, EntityRefs) is preserved verbatim.
        session.Tabs = tabs.ToList();
        session.ActiveTabId = activeTabId;
        session.LastActivity = DateTimeOffset.UtcNow;

        // Write-through (D-06): Redis hot tier first, then Cosmos warm tier (fire-and-forget).
        // Neither failure surfaces to the caller — matches the existing PersistMessageAsync contract.
        await WriteToRedisAsync(tenantId, sessionId, session, cancellationToken);
        _ = UpsertToCosmosAsync(session, CancellationToken.None);

        return true;
    }

    // =========================================================================
    // UpdateUploadedFilesAsync (chat-routing-redesign-r1 task 072 — architecture §6.1 + §7.1)
    // =========================================================================
    //
    // PLACEMENT JUSTIFICATION (CLAUDE.md §10 BFF Hygiene + ADR-013):
    //   - In-process extension of the existing AI session persistence pipeline.
    //   - NO new DI feature module — registration handled by existing AiPersistenceModule
    //     via the ISessionPersistenceService interface (ADR-010).
    //   - NO new service, NO new NuGet packages, NO new Cosmos container / doc-type.
    //     Architecture §7.1 explicitly reuses the existing `sessions` container.
    //   - Reuses the same Redis-hot + Cosmos-warm write-through pattern as SaveTabsAsync (D-06).
    //   - Additive Cosmos schema change (StoredSession.UploadedFiles) — backwards
    //     compatible with older documents (ADR-015 partition key /tenantId unchanged).
    //
    // STRATEGY: REPLACE (not merge).
    //   The upload-pipeline orchestrator (SessionFileEnrichmentService, task 066) returns
    //   the complete enriched-state snapshot for the session's uploaded files. Replacing the
    //   collection wholesale is simpler than per-FileId merge and avoids stale-data risk
    //   (e.g., a file deleted upstream lingering in storage). See architecture §6.1.
    //
    // ETAG / OPTIMISTIC CONCURRENCY:
    //   The peer SaveTabsAsync precedent does NOT use ETag (fire-and-forget UpsertItemAsync
    //   without IfMatchEtag). Matching that precedent: this method swallows Cosmos write
    //   failures at Warning level rather than surfacing concurrency exceptions to the caller.
    //   The session-document write rate is low (one write per uploaded file's enrichment
    //   completion) so last-writer-wins is acceptable per architecture §6.1.

    /// <inheritdoc/>
    public async Task<bool> UpdateUploadedFilesAsync(
        string sessionId,
        string tenantId,
        IReadOnlyList<ChatSessionFile> enrichedFiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(enrichedFiles);

        var stopwatch = Stopwatch.StartNew();

        // Load existing session: try Redis first, fall back to Cosmos. Mirrors SaveTabsAsync.
        var session = await LoadFromRedisAsync(tenantId, sessionId, cancellationToken)
            ?? await LoadFromCosmosAsync(tenantId, sessionId, cancellationToken);

        if (session is null)
        {
            stopwatch.Stop();
            _logger.LogInformation(
                "SessionPersistenceService.UpdateUploadedFilesAsync: session {SessionId} not found (tenant={TenantId}) — durationMs={DurationMs}",
                sessionId, tenantId, stopwatch.ElapsedMilliseconds);
            return false;
        }

        // REPLACE strategy (per architecture §6.1) — wholesale swap of the manifest with the
        // orchestrator's complete enrichment snapshot.
        session.UploadedFiles = MapToStored(enrichedFiles);
        session.LastActivity = DateTimeOffset.UtcNow;

        // Write-through (D-06): Redis hot tier first, then Cosmos warm tier (fire-and-forget).
        await WriteToRedisAsync(tenantId, sessionId, session, cancellationToken);
        _ = UpsertToCosmosAsync(session, CancellationToken.None);

        stopwatch.Stop();

        // ADR-015 Tier-1 logging: sessionId + fileCount + durationMs ONLY.
        // NEVER log per-file SummaryText / ClassifiedDocType / Sections content / FileName.
        _logger.LogInformation(
            "SessionPersistenceService.UpdateUploadedFilesAsync: persisted manifest for session {SessionId} (tenant={TenantId}, fileCount={FileCount}, durationMs={DurationMs})",
            sessionId, tenantId, enrichedFiles.Count, stopwatch.ElapsedMilliseconds);

        // chat-routing-redesign-r1 task 074 — emit context.upload_persisted (manifest write-through done).
        // ADR-015 Tier 1 SAFE: durationMs + IDs only. The fileId field is the MOST RECENT enriched
        // file (or empty if the manifest is empty — should not happen in practice but defensive).
        // The per-file emission contract is "one event per pipeline" — bulk persists carry the last
        // file as the representative anchor. Future per-file granular events can be added by
        // emitting inside the orchestrator's per-file enrichment loop.
        var sessionGuid = Guid.TryParse(sessionId, out var parsedSessionGuid) ? parsedSessionGuid : (Guid?)null;
        var representativeFileId = enrichedFiles.Count > 0 ? enrichedFiles[enrichedFiles.Count - 1].FileId : string.Empty;
        _contextEventEmitter.UploadPersisted(
            sessionId: sessionGuid,
            fileId: representativeFileId,
            durationMs: stopwatch.ElapsedMilliseconds,
            tenantId: tenantId);

        return true;
    }

    // =========================================================================
    // Private helpers — ChatSessionFile <-> StoredUploadedFile bridge (task 072)
    // =========================================================================
    //
    // ChatSessionFile (Models.Ai.Chat) uses PascalCase + no JsonPropertyName attributes.
    // StoredUploadedFile (Services.Ai.Sessions) uses camelCase via [JsonPropertyName].
    // These mappers bridge the two shapes. Kept private + focused: no generic mapper because
    // the property surface is small + stable + auditable.

    internal static List<StoredUploadedFile> MapToStored(IReadOnlyList<ChatSessionFile> files)
    {
        var result = new List<StoredUploadedFile>(files.Count);
        foreach (var file in files)
        {
            result.Add(new StoredUploadedFile
            {
                FileId = file.FileId,
                FileName = file.FileName,
                ContentType = file.ContentType,
                SizeBytes = file.SizeBytes,
                SearchDocumentIdsCsv = file.SearchDocumentIdsCsv,
                UploadedAt = file.UploadedAt,
                SummaryText = file.SummaryText,
                ClassifiedDocType = file.ClassifiedDocType,
                ClassifiedConfidence = file.ClassifiedConfidence,
                Sections = file.Sections
                    .Select(s => new StoredSectionInfo
                    {
                        Name = s.Name,
                        StartCharOffset = s.StartCharOffset,
                        EndCharOffset = s.EndCharOffset,
                        StartPage = s.StartPage,
                        EndPage = s.EndPage
                    })
                    .ToList(),
                TableMetadata = file.TableMetadata
                    .Select(t => new StoredTableInfo
                    {
                        Name = t.Name,
                        StartCharOffset = t.StartCharOffset,
                        Page = t.Page
                    })
                    .ToList(),
                Citations = file.Citations
                    .Select(c => new StoredCitationReference
                    {
                        SourceId = c.SourceId,
                        Quote = c.Quote,
                        Page = c.Page
                    })
                    .ToList(),
                PageCount = file.PageCount,
                Language = file.Language
            });
        }
        return result;
    }

    internal static List<ChatSessionFile> MapFromStored(IReadOnlyList<StoredUploadedFile> stored)
    {
        var result = new List<ChatSessionFile>(stored.Count);
        foreach (var s in stored)
        {
            result.Add(new ChatSessionFile(
                FileId: s.FileId,
                FileName: s.FileName,
                ContentType: s.ContentType,
                SizeBytes: s.SizeBytes,
                SearchDocumentIdsCsv: s.SearchDocumentIdsCsv,
                UploadedAt: s.UploadedAt)
            {
                SummaryText = s.SummaryText,
                ClassifiedDocType = s.ClassifiedDocType,
                ClassifiedConfidence = s.ClassifiedConfidence,
                Sections = s.Sections
                    .Select(x => new SectionInfo(
                        Name: x.Name,
                        StartCharOffset: x.StartCharOffset,
                        EndCharOffset: x.EndCharOffset,
                        StartPage: x.StartPage,
                        EndPage: x.EndPage))
                    .ToList(),
                TableMetadata = s.TableMetadata
                    .Select(x => new TableInfo(
                        Name: x.Name,
                        StartCharOffset: x.StartCharOffset,
                        Page: x.Page))
                    .ToList(),
                Citations = s.Citations
                    .Select(x => new CitationReference(
                        SourceId: x.SourceId,
                        Quote: x.Quote,
                        Page: x.Page))
                    .ToList(),
                PageCount = s.PageCount,
                Language = s.Language
            });
        }
        return result;
    }

    // =========================================================================
    // Internal helpers — ledger entry <-> Stored* bridge (ADR-040 / FR-P0-01)
    // =========================================================================
    //
    // Same bridge pattern as MapToStored/MapFromStored above: the domain records
    // (Models.Ai.Chat) are PascalCase System.Text.Json shapes; the Stored* classes
    // are camelCase Cosmos shapes. Payloads additionally convert JsonElement <->
    // raw-JSON string because StoredSession travels through BOTH System.Text.Json
    // (Redis via ITenantCache) and the Cosmos SDK's Newtonsoft-based serializer —
    // JsonElement does not survive the Newtonsoft leg.
    //
    // DARK at P0: called only by the ChatSessionManager persist/restore mappers;
    // no production code reads the mapped collections yet.

    internal static List<StoredSessionOutput> MapOutputsToStored(IReadOnlyList<SessionOutput>? outputs)
        => outputs is not { Count: > 0 }
            ? []
            : outputs.Select(o => new StoredSessionOutput
            {
                Key = o.Key,
                BindingId = o.BindingId,
                UcId = o.UcId,
                Turn = o.Turn,
                Disposition = o.Disposition,
                Payload = o.Payload.GetRawText(),
                WidgetId = o.WidgetId,
                SourceRefs = o.SourceRefs?.ToList(),
                CreatedAt = o.CreatedAt
            }).ToList();

    internal static IReadOnlyList<SessionOutput>? MapOutputsFromStored(List<StoredSessionOutput>? stored)
        => stored is not { Count: > 0 }
            ? null
            : stored.Select(s => new SessionOutput
            {
                Key = s.Key,
                BindingId = s.BindingId,
                UcId = s.UcId,
                Turn = s.Turn,
                Disposition = s.Disposition,
                Payload = ParsePayload(s.Payload),
                WidgetId = s.WidgetId,
                SourceRefs = s.SourceRefs,
                CreatedAt = s.CreatedAt
            }).ToList();

    internal static List<StoredToolChain> MapToolChainsToStored(IReadOnlyList<SessionToolChain>? chains)
        => chains is not { Count: > 0 }
            ? []
            : chains.Select(c => new StoredToolChain
            {
                Turn = c.Turn,
                CreatedAt = c.CreatedAt,
                Calls = c.Calls.Select(call => new StoredToolCall
                {
                    ToolId = call.ToolId,
                    ArgsSummary = call.ArgsSummary,
                    ResultCount = call.ResultCount,
                    Citations = call.Citations?.ToList(),
                    DurationMs = call.DurationMs
                }).ToList()
            }).ToList();

    internal static IReadOnlyList<SessionToolChain>? MapToolChainsFromStored(List<StoredToolChain>? stored)
        => stored is not { Count: > 0 }
            ? null
            : stored.Select(s => new SessionToolChain
            {
                Turn = s.Turn,
                CreatedAt = s.CreatedAt,
                Calls = s.Calls.Select(call => new SessionToolCall
                {
                    ToolId = call.ToolId,
                    ArgsSummary = call.ArgsSummary,
                    ResultCount = call.ResultCount,
                    Citations = call.Citations,
                    DurationMs = call.DurationMs
                }).ToList()
            }).ToList();

    internal static List<StoredWidgetEvent> MapWidgetEventsToStored(IReadOnlyList<SessionWidgetEvent>? events)
        => events is not { Count: > 0 }
            ? []
            : events.Select(e => new StoredWidgetEvent
            {
                WidgetId = e.WidgetId,
                EventType = e.EventType,
                Turn = e.Turn,
                EntryRefs = e.EntryRefs?.ToList(),
                Payload = e.Payload?.GetRawText(),
                CreatedAt = e.CreatedAt
            }).ToList();

    internal static IReadOnlyList<SessionWidgetEvent>? MapWidgetEventsFromStored(List<StoredWidgetEvent>? stored)
        => stored is not { Count: > 0 }
            ? null
            : stored.Select(s => new SessionWidgetEvent
            {
                WidgetId = s.WidgetId,
                EventType = s.EventType,
                Turn = s.Turn,
                EntryRefs = s.EntryRefs,
                Payload = s.Payload is null ? null : ParsePayload(s.Payload),
                CreatedAt = s.CreatedAt
            }).ToList();

    internal static List<StoredGate> MapGatesToStored(IReadOnlyList<SessionGate>? gates)
        => gates is not { Count: > 0 }
            ? []
            : gates.Select(g => new StoredGate
            {
                GateId = g.GateId,
                Kind = g.Kind,
                Status = g.Status,
                Turn = g.Turn,
                BindingId = g.BindingId,
                SideEffectClass = g.SideEffectClass,
                MissingFields = g.MissingFields is { Count: > 0 } ? g.MissingFields.ToList() : null,
                OutputKey = g.OutputKey,
                CreatedAt = g.CreatedAt,
                ResolvedAt = g.ResolvedAt
            }).ToList();

    internal static IReadOnlyList<SessionGate>? MapGatesFromStored(List<StoredGate>? stored)
        => stored is not { Count: > 0 }
            ? null
            : stored.Select(s => new SessionGate
            {
                GateId = s.GateId,
                Kind = s.Kind,
                Status = s.Status,
                Turn = s.Turn,
                BindingId = s.BindingId,
                SideEffectClass = s.SideEffectClass,
                MissingFields = s.MissingFields is { Count: > 0 } ? s.MissingFields : null,
                OutputKey = s.OutputKey,
                CreatedAt = s.CreatedAt,
                ResolvedAt = s.ResolvedAt
            }).ToList();

    // AIR2-038 / FR-A1-09 — ContextEnvelope-fingerprint ledger entries (ids/counts only, NFR-07).
    internal static List<StoredContextFingerprint> MapContextFingerprintsToStored(IReadOnlyList<SessionContextFingerprint>? fingerprints)
        => fingerprints is not { Count: > 0 }
            ? []
            : fingerprints.Select(f => new StoredContextFingerprint
            {
                Turn = f.Turn,
                FingerprintId = f.FingerprintId,
                SliceCount = f.SliceCount,
                CreatedAt = f.CreatedAt
            }).ToList();

    internal static IReadOnlyList<SessionContextFingerprint>? MapContextFingerprintsFromStored(List<StoredContextFingerprint>? stored)
        => stored is not { Count: > 0 }
            ? null
            : stored.Select(s => new SessionContextFingerprint
            {
                Turn = s.Turn,
                FingerprintId = s.FingerprintId,
                SliceCount = s.SliceCount,
                CreatedAt = s.CreatedAt
            }).ToList();

    /// <summary>
    /// Re-hydrates a raw-JSON payload string to a detached <see cref="System.Text.Json.JsonElement"/>.
    /// Malformed / empty payloads (which should not occur — the write side always emits
    /// <c>GetRawText()</c>) degrade to a JSON <c>null</c> element rather than failing the
    /// whole session restore.
    /// </summary>
    private static System.Text.Json.JsonElement ParsePayload(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return NullJsonElement();
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payload);
            return doc.RootElement.Clone();
        }
        catch (System.Text.Json.JsonException)
        {
            return NullJsonElement();
        }
    }

    private static System.Text.Json.JsonElement NullJsonElement()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("null");
        return doc.RootElement.Clone();
    }

    // =========================================================================
    // Private helpers — Redis
    // =========================================================================

    private async Task<StoredSession?> LoadFromRedisAsync(
        string tenantId,
        string sessionId,
        CancellationToken ct)
    {
        try
        {
            // Tenant-scoped via ITenantCache per FR-05.
            var session = await _cache.GetAsync<StoredSession>(
                tenantId, CacheResource, sessionId, CacheVersion, ct: ct);
            if (session is not null)
            {
                // Refresh sliding TTL on every access (ADR-009)
                await _cache.RefreshAsync(tenantId, CacheResource, sessionId, CacheVersion, ct: ct);
            }

            return session;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Redis read failed for session {SessionId} (tenant={TenantId}) — falling through to Cosmos DB",
                sessionId, tenantId);
            return null;
        }
    }

    private async Task WriteToRedisAsync(
        string tenantId,
        string sessionId,
        StoredSession session,
        CancellationToken ct)
    {
        try
        {
            // Sliding expiry per ADR-009 / NFR-07; tenant-scoped via ITenantCache per FR-05.
            await _cache.SetSlidingAsync(
                tenantId,
                CacheResource,
                sessionId,
                CacheVersion,
                session,
                RedisTtl,
                ct: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Redis write failed for session {SessionId} (tenant={TenantId}) — continuing without hot cache",
                sessionId, tenantId);
        }
    }

    // =========================================================================
    // Private helpers — Cosmos DB
    // =========================================================================

    private Container GetContainer() => _cosmosClient.GetContainer(_databaseName, ContainerName);

    /// <inheritdoc/>
    public async Task<SessionRetentionProbe> ProbeSessionRetentionAsync(
        string tenantId,
        string sessionId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(sessionId))
        {
            // A malformed question cannot be answered, and MUST NOT be answered "expired".
            return SessionRetentionProbe.Indeterminate;
        }

        try
        {
            var container = GetContainer();
            var response = await container.ReadItemAsync<StoredSession>(
                id: sessionId,
                partitionKey: new PartitionKey(tenantId),
                cancellationToken: ct);

            // The document's own ttl is the retention fact: null rides the container's 90-day default,
            // StoredSession.NeverExpireTtl (-1) is a FILED session and never expires.
            return SessionRetentionProbe.Found(response.Resource?.Ttl);
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The ONLY answer that can lead to a delete. A 404 on a point read against a live account
            // is definitive: either the TTL elapsed or the document was erased.
            return SessionRetentionProbe.Absent;
        }
        catch (OperationCanceledException)
        {
            // Shutdown / caller cancellation. Propagate — this is not "the session is gone" and it is
            // not an Indeterminate that should be logged as a retention anomaly either.
            throw;
        }
        catch (Exception ex)
        {
            // Throttling, transient network, a missing container, an unconfigured account. Every one of
            // these looks like "not found" to LoadFromCosmosAsync above, which is exactly why retention
            // does not use it (see ISessionPersistenceService.ProbeSessionRetentionAsync remarks).
            _logger.LogWarning(ex,
                "SessionPersistenceService: retention probe could not determine whether session {SessionId} " +
                "still exists (tenant={TenantId}) — reporting Indeterminate, which RETAINS.",
                sessionId, tenantId);

            return SessionRetentionProbe.Indeterminate;
        }
    }

    private async Task<StoredSession?> LoadFromCosmosAsync(
        string tenantId,
        string sessionId,
        CancellationToken ct,
        bool reportReadFaults = false)
    {
        try
        {
            var container = GetContainer();
            var response = await container.ReadItemAsync<StoredSession>(
                id: sessionId,
                partitionKey: new PartitionKey(tenantId),
                cancellationToken: ct);

            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception ex) when (!reportReadFaults)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Cosmos DB read failed for session {SessionId} (tenant={TenantId}) — returning null",
                sessionId, tenantId);
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RecentSessionInfo>> ListRecentSessionsAsync(
        string tenantId,
        string ownerOid,
        int limit,
        CancellationToken ct = default)
    {
        // Issue #863 — an unidentifiable caller gets NOTHING, never the unfiltered tenant list.
        // Empty-not-throw matches this method's existing degrade-gracefully contract, and the
        // endpoint answers 401 before ever reaching here; this is the second line of defence.
        if (string.IsNullOrEmpty(tenantId) || string.IsNullOrWhiteSpace(ownerOid))
        {
            return Array.Empty<RecentSessionInfo>();
        }

        var capped = Math.Clamp(limit, 1, 50);

        try
        {
            var container = GetContainer();

            // Project ONLY the fields the History list needs (never the full messages array) — the
            // first message's content is the title seed (pre-FR-D4 fallback). FR-D4 (task 032) adds
            // c.title: the persisted, writable session title. FR-D7 (spaarkeai-assistant-enhancements-r2,
            // DI-01) adds ARRAY_LENGTH(c.messages) AS messageCount (a scalar count, never the message
            // bodies) and c.tabs (already-persisted NFR-09 workspace-tab metadata — displayName only is
            // read downstream, see BuildTabSummary) so the History row can render a preview + message
            // count + tab summary. ORDER BY lastActivity DESC uses the default range index; ISO-8601
            // timestamps sort chronologically as strings.
            //
            // Issue #863 — `c.ownerOid = @ownerOid` is the ownership predicate. It is written as an
            // EQUALITY against the caller's oid, never as `(c.ownerOid = @ownerOid OR NOT IS_DEFINED(
            // c.ownerOid))`: an IS_DEFINED escape hatch would re-list every pre-#863 session to every
            // user, which is the exact disclosure this line closes and would do so on the oldest —
            // therefore most numerous — documents. Sessions without an owner match nobody. Intended.
            var query = new QueryDefinition(
                "SELECT TOP @limit c.id, c.sessionId, c.lastActivity, c.conversationSummary, " +
                "c.entityRefs, c.messages[0].content AS firstMessage, c.title, " +
                "ARRAY_LENGTH(c.messages) AS messageCount, c.tabs " +
                "FROM c WHERE c.tenantId = @tenantId AND c.ownerOid = @ownerOid " +
                "ORDER BY c.lastActivity DESC")
                .WithParameter("@limit", capped)
                .WithParameter("@tenantId", tenantId)
                .WithParameter("@ownerOid", ownerOid);

            using var iterator = container.GetItemQueryIterator<RecentSessionProjection>(
                query,
                requestOptions: new QueryRequestOptions
                {
                    PartitionKey = new PartitionKey(tenantId),
                    MaxItemCount = capped,
                });

            var results = new List<RecentSessionInfo>(capped);
            while (iterator.HasMoreResults)
            {
                var page = await iterator.ReadNextAsync(ct);
                foreach (var p in page)
                {
                    var sessionId = !string.IsNullOrEmpty(p.SessionId) ? p.SessionId : p.Id;
                    if (string.IsNullOrEmpty(sessionId))
                    {
                        continue;
                    }

                    var entity = p.EntityRefs is { Count: > 0 } ? p.EntityRefs[0] : null;
                    results.Add(new RecentSessionInfo(
                        SessionId: sessionId,
                        Title: !string.IsNullOrWhiteSpace(p.Title) ? p.Title : BuildSessionTitle(p, entity),
                        EntityType: entity?.EntityType,
                        EntityName: entity?.DisplayName,
                        PlaybookName: null,
                        UpdatedAt: p.LastActivity,
                        Preview: BuildPreview(p),
                        MessageCount: p.MessageCount,
                        TabSummary: BuildTabSummary(p.Tabs)));
                }
            }

            return results;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Cosmos list-recent-sessions failed (tenant={TenantId}) — returning empty",
                tenantId);
            return Array.Empty<RecentSessionInfo>();
        }
    }

    /// <summary>
    /// FALLBACK ONLY (FR-D4, task 032): derives a short, single-line display title for the
    /// History list from the cheapest available signal when the session has no persisted
    /// <see cref="RecentSessionProjection.Title"/> yet (pre-FR-D4 sessions, or a session that has
    /// not exchanged its first message). Once <c>StoredSession.Title</c> is set,
    /// <see cref="ListRecentSessionsAsync"/> uses it directly and this method is not consulted —
    /// the persisted title is the ONE source of truth (no double-sourcing).
    /// </summary>
    private static string BuildSessionTitle(RecentSessionProjection p, SessionEntityRef? entity)
    {
        var seed = FirstNonWhitespace(p.FirstMessage, p.ConversationSummary, entity?.DisplayName);
        if (!string.IsNullOrWhiteSpace(seed))
        {
            return TruncateSingleLine(seed, TitleMaxLength);
        }
        // No content yet — a stable, human-readable fallback.
        return $"Conversation · {p.LastActivity.UtcDateTime:MMM d, HH:mm} UTC";
    }

    /// <summary>
    /// FR-D7 (spaarkeai-assistant-enhancements-r2, DI-01) — derives the History row's last-message
    /// preview: <c>conversationSummary ?? firstMessage</c>, single-line, bounded to
    /// <see cref="PreviewMaxLength"/> chars. Unlike <see cref="BuildSessionTitle"/> this has NO
    /// placeholder fallback — a session with neither field populated simply omits the preview
    /// (the client (<c>HistoryOverlay.tsx</c> <c>mapSession</c>) renders nothing when `preview` is
    /// absent, which is correct; a title always needs a fallback, a preview does not).
    /// ADR-015 Tier 3 (user's own History list — same class of data as the existing title/
    /// conversationSummary already returned by this endpoint): a short, bounded snippet of the
    /// user's own content, not full message content.
    /// </summary>
    private static string? BuildPreview(RecentSessionProjection p)
    {
        var seed = FirstNonWhitespace(p.ConversationSummary, p.FirstMessage);
        return string.IsNullOrWhiteSpace(seed) ? null : TruncateSingleLine(seed, PreviewMaxLength);
    }

    /// <summary>
    /// FR-D7 (DI-01) — joins the session's persisted workspace-tab <c>displayName</c>s (e.g.
    /// "Email · Compose") for the History row's tab summary. Only <see cref="StoredWorkspaceTab.DisplayName"/>
    /// is read — never <c>widgetData</c> (opaque, potentially larger payload; out of scope for a list
    /// row). Empty/absent tabs → null (client omits the segment; never renders "undefined").
    /// </summary>
    private static string? BuildTabSummary(List<StoredWorkspaceTab>? tabs)
    {
        if (tabs is not { Count: > 0 })
        {
            return null;
        }

        var names = tabs
            .Select(t => t.DisplayName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        return names.Count > 0 ? string.Join(" · ", names) : null;
    }

    /// <summary>Shared single-line truncation used by <see cref="BuildSessionTitle"/> and <see cref="BuildPreview"/>.</summary>
    private static string TruncateSingleLine(string text, int maxLength)
    {
        var oneLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length > maxLength ? oneLine[..(maxLength - 3)] + "…" : oneLine;
    }

    /// <summary>Title fallback bound (unchanged from the pre-FR-D7 80-char cap).</summary>
    private const int TitleMaxLength = 80;

    /// <summary>FR-D7 preview bound — a short snippet, not full content (ADR-015 Tier 3).</summary>
    private const int PreviewMaxLength = 140;

    private static string? FirstNonWhitespace(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
            {
                return c;
            }
        }
        return null;
    }

    /// <summary>
    /// Cosmos projection for <see cref="ListRecentSessionsAsync"/> — never the full message list.
    /// Internal (not private), mirroring the codebase's established test seam convention (e.g.
    /// <c>CosmosPromptDocument</c>), so <c>Sprk.Bff.Api.Tests</c> (InternalsVisibleTo, see .csproj)
    /// can construct fixtures for the FR-D7 projection-mapping test without reflection.
    /// </summary>
    internal sealed class RecentSessionProjection
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("sessionId")]
        public string SessionId { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("lastActivity")]
        public DateTimeOffset LastActivity { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("conversationSummary")]
        public string? ConversationSummary { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("entityRefs")]
        public List<SessionEntityRef>? EntityRefs { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("firstMessage")]
        public string? FirstMessage { get; set; }

        /// <summary>FR-D4 (task 032) — the persisted, writable session title. Null for sessions that pre-date the field.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("title")]
        public string? Title { get; set; }

        /// <summary>FR-D7 (DI-01) — <c>ARRAY_LENGTH(c.messages)</c>. Null only if the query omits it (never negative).</summary>
        [System.Text.Json.Serialization.JsonPropertyName("messageCount")]
        public int? MessageCount { get; set; }

        /// <summary>FR-D7 (DI-01) — the session's persisted NFR-09 workspace tabs. Empty/null for sessions with no non-Home tabs.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("tabs")]
        public List<StoredWorkspaceTab>? Tabs { get; set; }
    }

    /// <summary>
    /// Fire-and-forget Cosmos DB upsert. Uses retry via Polly-style backoff is not needed here
    /// because CosmosClient has built-in retry policy. Any remaining failure is logged and swallowed
    /// so it never blocks the streaming SSE response.
    /// </summary>
    private async Task UpsertToCosmosAsync(StoredSession session, CancellationToken ct)
    {
        try
        {
            var container = GetContainer();
            await container.UpsertItemAsync(
                item: session,
                partitionKey: new PartitionKey(session.TenantId),
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            // Logged at Warning — not re-thrown. Cosmos failure must not surface to the user (ADR-015 D-06).
            // ALSO emit an alertable metric (R-5, 2026-08-18): a swallowed Warning alone let the
            // ttl:null → 400 write outage stay invisible for 11 days. cosmos.write_failures{container}
            // makes a persistent write-stoppage detectable without any failing request.
            Sprk.Bff.Api.Telemetry.CosmosPersistenceTelemetry.RecordWriteFailure("sessions");
            _logger.LogWarning(ex,
                "SessionPersistenceService: Cosmos DB write failed for session {SessionId} (tenant={TenantId}, store=Cosmos) — streaming continues",
                session.SessionId, session.TenantId);
        }
    }

    // =========================================================================
    // Private helpers — Factory
    // =========================================================================

    private static StoredSession CreateEmptySession(string tenantId, string sessionId)
    {
        var now = DateTimeOffset.UtcNow;
        return new StoredSession
        {
            Id = sessionId,
            SessionId = sessionId,
            TenantId = tenantId,
            Messages = [],
            WidgetStates = [],
            CreatedAt = now,
            LastActivity = now
        };
    }
}
