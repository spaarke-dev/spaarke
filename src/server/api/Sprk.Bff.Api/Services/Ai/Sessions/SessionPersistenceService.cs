using System.Diagnostics;
using Microsoft.Azure.Cosmos;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Telemetry;
using StackExchange.Redis;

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
/// Every read prefers Redis. When Redis does not take a document, its older copy is removed once Cosmos DB has taken the document
/// (see <c>WriteThroughAsync</c>, the one way a changed document is written). Reads return the older copy until it is removed or
/// replaced. A removal that fails is tried again with growing pauses, for as long as Redis keeps a copy nobody reads
/// (<see cref="RedisTtl"/>), and stops when Redis takes a newer document. A tab save answers 503 when its write did not reach the
/// copy the next read returns. When Cosmos DB does not take a document that Redis took, reads return it from Redis and the next
/// write, which starts from it, writes all of it to Cosmos DB. When neither store took it, the older documents stay.
///
/// The gates, the running writes and the pending removals are kept per process. That a session was deleted is kept in Redis, for
/// every instance: each copy is written through <see cref="DeletedSessionMarker.WriteUnlessDeletedAsync"/>.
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

    /// <summary>The stable error code of an answer that needs the stored session when it could not be read or written (503).</summary>
    internal const string StoreUnavailableCode = "session.store-unavailable";

    /// <summary>
    /// Whether <paramref name="ex"/> says that Redis or Cosmos DB could not be reached or did not carry out a call (a refused
    /// credential and a store's own timeout included), rather than a defect or a caller that left.
    /// </summary>
    internal static bool IsStoreFault(Exception ex, CancellationToken caller) =>
        !caller.IsCancellationRequested
        && ex is RedisException or TimeoutException or CosmosException or OperationCanceledException or HttpRequestException
            or System.Net.Sockets.SocketException or Azure.RequestFailedException or Azure.Identity.AuthenticationFailedException;

    /// <summary>The stable error code of a tab save after which the stored session would be larger than <see cref="MaxSessionBytes"/> (413).</summary>
    internal const string TabsTooLargeCode = "session.tabs-too-large";

    /// <summary>
    /// The largest stored session a tab save may leave behind, in bytes as the warm store holds it. Cosmos DB takes an item of at
    /// most 2 MB; the difference is room for the conversation, which grows after the save.
    /// </summary>
    internal const int MaxSessionBytes = 1536 * 1024;

    /// <summary>
    /// One writer at a time per session within this process, for the methods that read the stored document, change part of it and
    /// write it back. The service is scoped, so the gates are static; sessions share a fixed number of them, so nothing accumulates.
    /// </summary>
    private static readonly SemaphoreSlim[] WriteGates =
        Enumerable.Range(0, 512).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>The last warm-store write of each gate: the next one starts after it, so the warm store ends with the newest document.</summary>
    private static readonly Task[] LastWarmWrites = Enumerable.Repeat(Task.CompletedTask, WriteGates.Length).ToArray();

    /// <summary>
    /// Per gate, the warm-store writes that may still be running, an overtaken one included: a delete waits for those of its
    /// session. Read and changed only while holding the gate.
    /// </summary>
    private static readonly List<(string TenantId, string SessionId, Task Write)>[] RunningWarmWrites =
        Enumerable.Range(0, WriteGates.Length).Select(_ => new List<(string, string, Task)>()).ToArray();

    /// <summary>
    /// Per gate, the hot copies that are older than a document Redis did not take, until they are removed or replaced. Read and
    /// changed only while holding the gate.
    /// </summary>
    private static readonly List<OlderHotCopy>[] OlderHotCopies = Enumerable.Range(0, WriteGates.Length).Select(_ => new List<OlderHotCopy>()).ToArray();

    private sealed class OlderHotCopy(string tenantId, string sessionId)
    {
        public string TenantId { get; } = tenantId;

        public string SessionId { get; } = sessionId;
    }

    /// <summary>How long a warm-store write is waited for. A write that hangs holds up nobody for longer.</summary>
    private static readonly TimeSpan WarmWriteWait = TimeSpan.FromSeconds(10);

    /// <summary>The pause after the first failed removal of an older hot copy; each next one is twice as long, up to the longest.</summary>
    private static readonly TimeSpan FirstRemovalPause = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan LongestRemovalPause = TimeSpan.FromMinutes(5);

    /// <summary>The clock of the waits above.</summary>
    internal TimeProvider Time { get; init; } = TimeProvider.System;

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
        await ChangeOrCreateAsync(tenantId, sessionId, session => session.Messages.Add(message), ct);
    }

    /// <summary>
    /// Changes the stored document, or an empty one when there is none, and writes it through. A failure of either store is
    /// logged and does not reach the caller.
    /// </summary>
    private async Task ChangeOrCreateAsync(string tenantId, string sessionId, Action<StoredSession> change, CancellationToken ct)
    {
        var gate = await EnterWriteGateAsync(tenantId, sessionId, ct);
        try
        {
            var session = (await ReadStoredAsync(tenantId, sessionId, ct)).Session ?? CreateEmptySession(tenantId, sessionId);
            change(session);
            session.LastActivity = DateTimeOffset.UtcNow;
            await WriteThroughAsync(gate, session);
        }
        finally
        {
            WriteGates[gate].Release();
        }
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

        // Re-warm Redis so subsequent requests hit the hot path. One writer at a time: a save that lands in between is not
        // replaced by the older warm copy.
        var gate = await EnterWriteGateAsync(tenantId, sessionId, ct);
        try
        {
            var (stored, _) = await ReadStoredAsync(tenantId, sessionId, ct, reportReadFaults);
            if (stored is not null)
            {
                await WriteToRedisAsync(tenantId, sessionId, stored);
            }

            return stored;
        }
        finally
        {
            WriteGates[gate].Release();
        }
    }

    /// <inheritdoc/>
    public async Task PersistSummaryAsync(
        string tenantId,
        string sessionId,
        SessionSummary summary,
        CancellationToken ct = default)
    {
        // The structured summary is written alongside the verbatim messages (never remove messages).
        await ChangeOrCreateAsync(tenantId, sessionId, session => session.Summary = summary, ct);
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

        // The gate is held to the end, so no read brings the document back to Redis between the two deletes. Every warm-store write
        // of the session that is still running is waited for first: one that landed after the delete would bring the session back.
        // When one is still running after the wait, nothing is deleted. Redis goes first: when it fails, both copies are still
        // there; when Cosmos DB fails after it, the session is still listed and read from Cosmos DB. Deleting again completes each.
        // The session is marked as deleted before either goes, so no write or read of any instance brings a copy back.
        var gate = await EnterWriteGateAsync(tenantId, sessionId, ct);
        try
        {
            var running = Task.WhenAll(RunningWarmWrites[gate]
                .Where(w => w.TenantId == tenantId && w.SessionId == sessionId)
                .Select(w => w.Write));
            if (!await CompletesInTimeAsync(running, ct) || !await DeleteBothCopiesAsync(tenantId, sessionId, ct))
            {
                throw DeleteIncomplete();
            }

            OlderHotCopies[gate].RemoveAll(older => older.TenantId == tenantId && older.SessionId == sessionId);
        }
        finally
        {
            WriteGates[gate].Release();
        }
    }

    /// <summary>
    /// Marks the session as deleted and deletes both copies. True when they are gone; otherwise the marker is withdrawn, before
    /// the gate opens for the next write.
    /// </summary>
    private async Task<bool> DeleteBothCopiesAsync(string tenantId, string sessionId, CancellationToken ct)
    {
        try
        {
            await DeletedSessionMarker.SetAsync(_cache, tenantId, sessionId, DeletedSessionMarker.RunningDeleteTtl);
            if (await RemoveHotCopyAsync(tenantId, sessionId) && await DeleteFromCosmosAsync(tenantId, sessionId, ct))
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: session {SessionId} could not be marked as deleted (tenant={TenantId}) — neither stored copy was deleted",
                sessionId, tenantId);
        }

        await DeletedSessionMarker.WithdrawAsync(_cache, _logger, tenantId, sessionId);
        return false;
    }

    /// <summary>The 503 of a delete that a store did not carry out. Deleting again completes it.</summary>
    internal static SdapProblemException DeleteIncomplete() => new(
        StoreUnavailableCode, "Service Unavailable", "The session could not be deleted completely right now. Try again shortly.",
        StatusCodes.Status503ServiceUnavailable);

    /// <summary>Deletes the document from Cosmos DB (GDPR Art. 17 erasure). True when it is gone.</summary>
    private async Task<bool> DeleteFromCosmosAsync(string tenantId, string sessionId, CancellationToken ct)
    {
        try
        {
            var container = GetContainer();
            await container.DeleteItemAsync<StoredSession>(
                id: sessionId,
                partitionKey: new PartitionKey(tenantId),
                cancellationToken: ct);
            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Already gone — idempotent delete is safe
            _logger.LogDebug(
                "SessionPersistenceService: Cosmos delete skipped — session {SessionId} not found (tenant={TenantId})",
                sessionId, tenantId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Cosmos delete failed for session {SessionId} (tenant={TenantId}) — the session is still stored",
                sessionId, tenantId);
            return false;
        }
    }

    /// <inheritdoc/>
    public async Task PersistSessionAsync(StoredSession session, CancellationToken ct = default, bool awaitCosmosWrite = false)
    {
        Task warmWrite;
        var gate = await EnterWriteGateAsync(session.TenantId, session.SessionId, ct);
        try
        {
            // The open tabs and the active tab are written only by the tab save, so the document written here keeps the stored
            // ones. When the stored document could not be read, nothing is written: the next write carries this session again.
            var (stored, answered) = await ReadStoredAsync(session.TenantId, session.SessionId, ct);
            if (!answered)
            {
                _logger.LogWarning(
                    "SessionPersistenceService: stored session {SessionId} could not be read (tenant={TenantId}) — document not written, so its open tabs are kept",
                    session.SessionId, session.TenantId);
                return;
            }

            if (stored is not null)
            {
                session.Tabs = stored.Tabs;
                session.ActiveTabId = stored.ActiveTabId;
            }

            // A failure does not reach the turn. When reads still return an older document, that document misses only what this
            // turn added to the conversation: the turn did not change the open tabs, and the next turn writes the whole conversation.
            (_, warmWrite) = await WriteThroughAsync(gate, session);
        }
        finally
        {
            WriteGates[gate].Release();
        }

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
            await warmWrite;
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
    public Task<bool> SaveTabsAsync(
        string sessionId,
        string tenantId,
        IReadOnlyList<StoredWorkspaceTab> tabs,
        string? activeTabId,
        IReadOnlyCollection<string>? closedTabIds = null,
        IReadOnlyCollection<string>? discardedDraftTabIds = null,
        IReadOnlyCollection<string>? knownTabIds = null,
        CancellationToken cancellationToken = default) =>
        SaveTabsReportingFaultsAsync(sessionId, tenantId, session =>
        {
            // Mutate only tab-related fields + LastActivity. All other state (Messages, WidgetStates,
            // Summary, EntityRefs) is preserved verbatim.
            var tabsBefore = session.Tabs;
            var merged = SessionTabMerge.Merge(tabsBefore, tabs, closedTabIds, discardedDraftTabIds, knownTabIds);
            session.Tabs = merged;
            session.ActiveTabId = activeTabId;
            session.LastActivity = DateTimeOffset.UtcNow;
            var bytes = StoredBytesOf(session);
            if (bytes <= MaxSessionBytes)
            {
                return;
            }

            // A session that is over the limit already can still be saved when its tabs do not grow.
            session.Tabs = tabsBefore;
            if (bytes > StoredBytesOf(session))
            {
                throw new SdapProblemException(
                    TabsTooLargeCode,
                    "Open tabs too large",
                    "The open tabs are too large to keep with this session. Save or close a draft. Nothing of this save was stored.",
                    StatusCodes.Status413PayloadTooLarge);
            }

            session.Tabs = merged;
        }, cancellationToken);

    /// <summary>The size of <paramref name="session"/> as the warm store holds it: its JSON, escaped as the Cosmos client writes it.</summary>
    private static int StoredBytesOf(StoredSession session) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(session, AiPersistenceModule.CosmosJsonSerializerOptions).Length;

    /// <summary>A tab save: a stored session that cannot be read, or whose write did not hold, is a <see cref="StoreUnavailableCode"/>.</summary>
    private async Task<bool> SaveTabsReportingFaultsAsync(
        string sessionId, string tenantId, Action<StoredSession> change, CancellationToken ct)
    {
        var outcome = await ChangeStoredTabsAsync(sessionId, tenantId, change, ct);
        return outcome == TabWrite.Written
            || (outcome == TabWrite.NoSession
                ? false
                : throw new SdapProblemException(
                    StoreUnavailableCode, "Service Unavailable", "The open tabs could not be saved right now. Try again shortly.",
                    StatusCodes.Status503ServiceUnavailable));
    }

    /// <summary>What became of a change of the stored tabs.</summary>
    private enum TabWrite
    {
        /// <summary>The stored session could not be read, neither store took the write, or Redis kept an older document.</summary>
        StoreFault,

        /// <summary>Neither store holds the session.</summary>
        NoSession,

        /// <summary>A store took the write, and the next read returns it.</summary>
        Written,
    }

    /// <inheritdoc/>
    public async Task<bool> RecordReturnedTabsAsync(
        string sessionId,
        string tenantId,
        IReadOnlyCollection<string> withheldTabIds,
        IReadOnlyCollection<string> returnedTabIds,
        CancellationToken cancellationToken = default) =>
        await ChangeStoredTabsAsync(sessionId, tenantId, session => session.Tabs = session.Tabs
            .Select(tab =>
                withheldTabIds.Contains(tab.Id) ? tab with { Withheld = StoredWorkspaceTab.WithheldNow }
                : tab.Withheld is not null && returnedTabIds.Contains(tab.Id) ? tab with { Withheld = StoredWorkspaceTab.WithheldBefore }
                : tab)
            .ToList(), cancellationToken) == TabWrite.Written;

    /// <summary>
    /// Reads the stored document, changes its tab fields and writes it back (D-06 write-through), one writer at a time.
    /// </summary>
    private async Task<TabWrite> ChangeStoredTabsAsync(
        string sessionId, string tenantId, Action<StoredSession> change, CancellationToken cancellationToken)
    {
        var gate = await EnterWriteGateAsync(tenantId, sessionId, cancellationToken);
        try
        {
            var (session, answered) = await ReadStoredAsync(tenantId, sessionId, cancellationToken);
            if (session is null)
            {
                _logger.LogDebug(
                    "SessionPersistenceService: session {SessionId} not read (tenant={TenantId}, storeAnswered={Answered}) — its tabs were not written",
                    sessionId, tenantId, answered);
                return answered ? TabWrite.NoSession : TabWrite.StoreFault;
            }

            change(session);

            var (holds, _) = await WriteThroughAsync(gate, session);
            return holds ? TabWrite.Written : TabWrite.StoreFault;
        }
        finally
        {
            WriteGates[gate].Release();
        }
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
        bool holds;

        // One writer at a time, so a tab save or a chat turn that overlaps this one is not undone by it.
        var gate = await EnterWriteGateAsync(tenantId, sessionId, cancellationToken);
        try
        {
            // Load existing session: try Redis first, fall back to Cosmos. Mirrors SaveTabsAsync.
            var (session, _) = await ReadStoredAsync(tenantId, sessionId, cancellationToken);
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

            (holds, _) = await WriteThroughAsync(gate, session);
        }
        finally
        {
            WriteGates[gate].Release();
        }

        stopwatch.Stop();
        if (!holds)
        {
            _logger.LogWarning(
                "SessionPersistenceService.UpdateUploadedFilesAsync: manifest of session {SessionId} is not what the next read returns (tenant={TenantId}, fileCount={FileCount}, durationMs={DurationMs})",
                sessionId, tenantId, enrichedFiles.Count, stopwatch.ElapsedMilliseconds);
            return false;
        }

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
                SourceDocumentId = file.SourceDocumentId,
                ContentHash = file.ContentHash,
                TextCheckHash = file.TextCheck?.TextHash,
                TextCheckState = file.TextCheck?.State.ToString(),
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
                SourceDocumentId = s.SourceDocumentId,
                ContentHash = s.ContentHash,
                TextCheck = s.TextCheckHash is not null && Enum.TryParse<SessionFileCheckState>(s.TextCheckState, out var state)
                    ? new SessionFileCheck(s.TextCheckHash, state)
                    : null,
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
                DocumentRef = o.DocumentRef,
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
                DocumentRef = s.DocumentRef,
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

    /// <summary>What became of a write to Redis.</summary>
    private enum HotWrite
    {
        /// <summary>Redis did not take the document.</summary>
        NotTaken,

        /// <summary>Redis holds the document.</summary>
        Taken,

        /// <summary>The session is deleted, so Redis does not hold the document.</summary>
        SessionDeleted,
    }

    /// <summary>
    /// The one way a document is put in Redis, by a write and by a read that brings it back from Cosmos DB. Not tied to the
    /// request: a client that leaves does not make it look as if Redis had not taken the document.
    /// </summary>
    private async Task<HotWrite> WriteToRedisAsync(
        string tenantId,
        string sessionId,
        StoredSession session)
    {
        try
        {
            // Sliding expiry per ADR-009 / NFR-07; tenant-scoped via ITenantCache per FR-05.
            var written = await DeletedSessionMarker.WriteUnlessDeletedAsync(
                _cache, _logger, tenantId, sessionId,
                write: () => _cache.SetSlidingAsync(
                    tenantId,
                    CacheResource,
                    sessionId,
                    CacheVersion,
                    session,
                    RedisTtl,
                    ct: CancellationToken.None),
                takeBack: () => RemoveHotCopyAsync(tenantId, sessionId));
            return written ? HotWrite.Taken : HotWrite.SessionDeleted;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Redis write failed for session {SessionId} (tenant={TenantId}) — continuing without hot cache",
                sessionId, tenantId);
            return HotWrite.NotTaken;
        }
    }

    /// <summary>Removes the hot copy. Not tied to the request: a client that leaves does not leave an older copy behind.</summary>
    private async Task<bool> RemoveHotCopyAsync(string tenantId, string sessionId)
    {
        try
        {
            await _cache.RemoveAsync(tenantId, CacheResource, sessionId, CacheVersion, ct: CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Redis delete failed for session {SessionId} (tenant={TenantId}) — Redis may hold an older document",
                sessionId, tenantId);
            return false;
        }
    }

    /// <summary>
    /// The one way a changed document is written (D-06 write-through): Redis, then Cosmos DB in the order of the gate. Call it while
    /// holding the gate. <c>Holds</c>: a store took the document and the next read returns it. The document of a deleted session is
    /// not written.
    /// </summary>
    /// <remarks>
    /// When Redis does not take it, the older Redis copy is removed after Cosmos DB took the document, not before: Redis can hold
    /// a change that Cosmos DB did not take, and the document written here contains it. Cosmos DB is waited for at most
    /// <see cref="WarmWriteWait"/>; when it takes the document later, the copy is removed then. A removal that fails is tried
    /// again (<see cref="RemoveHotCopyAfterAsync"/>). When Cosmos DB does not take the document at all, the copy stays: it is the
    /// newest document there is. One removal per session goes on: once Cosmos DB took a document, those of the session's earlier
    /// documents end.
    /// </remarks>
    private async Task<(bool Holds, Task WarmWrite)> WriteThroughAsync(int gate, StoredSession session)
    {
        var hotWrite = await WriteToRedisAsync(session.TenantId, session.SessionId, session);
        if (hotWrite == HotWrite.SessionDeleted)
        {
            return (false, Task.CompletedTask);
        }

        var warmWrite = EnqueueWarmWrite(gate, session);
        if (hotWrite == HotWrite.Taken)
        {
            // The Redis copy is the newest document again, so the removal of an earlier one stops.
            OlderHotCopies[gate].RemoveAll(older => older.TenantId == session.TenantId && older.SessionId == session.SessionId);
            return (true, warmWrite);
        }

        var removalPause = TimeSpan.Zero;
        if (await CompletesInTimeAsync(warmWrite, CancellationToken.None))
        {
            if (!await warmWrite)
            {
                return (false, warmWrite);
            }

            OlderHotCopies[gate].RemoveAll(older => older.TenantId == session.TenantId && older.SessionId == session.SessionId);
            if (await RemoveHotCopyAsync(session.TenantId, session.SessionId))
            {
                return (true, warmWrite);
            }

            removalPause = FirstRemovalPause;
        }

        var olderCopy = new OlderHotCopy(session.TenantId, session.SessionId);
        OlderHotCopies[gate].Add(olderCopy);
        _ = RemoveHotCopyAfterAsync(gate, olderCopy, warmWrite, removalPause);
        return (false, warmWrite);
    }

    /// <summary>
    /// Removes <paramref name="older"/> once Cosmos DB took the newer document, trying again with growing pauses. It stops when
    /// either store takes a newer document, when the session is deleted, and after <see cref="RedisTtl"/>.
    /// </summary>
    private async Task RemoveHotCopyAfterAsync(int gate, OlderHotCopy older, Task<bool> warmWrite, TimeSpan pause)
    {
        var warmWritten = await warmWrite;
        var lastTry = Time.GetUtcNow() + RedisTtl;
        while (true)
        {
            if (pause > TimeSpan.Zero)
            {
                await Task.Delay(pause, Time);
            }

            await WriteGates[gate].WaitAsync();
            try
            {
                if (!OlderHotCopies[gate].Contains(older))
                {
                    return;
                }

                if (warmWritten)
                {
                    var earlier = OlderHotCopies[gate].TakeWhile(copy => copy != older).ToHashSet();
                    OlderHotCopies[gate].RemoveAll(copy =>
                        earlier.Contains(copy) && copy.TenantId == older.TenantId && copy.SessionId == older.SessionId);
                }

                if (!warmWritten || await RemoveHotCopyAsync(older.TenantId, older.SessionId) || Time.GetUtcNow() >= lastTry)
                {
                    OlderHotCopies[gate].Remove(older);
                    return;
                }
            }
            finally
            {
                WriteGates[gate].Release();
            }

            pause = pause == TimeSpan.Zero ? FirstRemovalPause
                : pause * 2 < LongestRemovalPause ? pause * 2
                : LongestRemovalPause;
        }
    }

    /// <summary>Waits for <paramref name="write"/>, at most <see cref="WarmWriteWait"/>. True when it is done.</summary>
    private async Task<bool> CompletesInTimeAsync(Task write, CancellationToken ct)
    {
        if (!write.IsCompleted)
        {
            await Task.WhenAny(write, Task.Delay(WarmWriteWait, Time, ct));
        }

        return write.IsCompleted;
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

    /// <summary>
    /// The stored document (Redis, then Cosmos), and whether the stores answered. A read that failed is not "no document".
    /// </summary>
    private async Task<(StoredSession? Session, bool Answered)> ReadStoredAsync(
        string tenantId, string sessionId, CancellationToken ct, bool reportReadFaults = false) =>
        await LoadFromRedisAsync(tenantId, sessionId, ct) is { } cached
            ? (cached, true)
            : await ReadCosmosAsync(tenantId, sessionId, ct, reportReadFaults);

    private async Task<(StoredSession? Session, bool Answered)> ReadCosmosAsync(
        string tenantId, string sessionId, CancellationToken ct, bool reportReadFaults = false)
    {
        try
        {
            var container = GetContainer();
            var response = await container.ReadItemAsync<StoredSession>(
                id: sessionId,
                partitionKey: new PartitionKey(tenantId),
                cancellationToken: ct);

            return (response.Resource, true);
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return (null, true);
        }
        catch (Exception ex) when (!reportReadFaults)
        {
            _logger.LogWarning(ex,
                "SessionPersistenceService: Cosmos DB read failed for session {SessionId} (tenant={TenantId}) — returning null",
                sessionId, tenantId);
            return (null, false);
        }
    }

    /// <summary>Waits for the session's turn to write; returns the index of the gate the caller must release.</summary>
    private static async Task<int> EnterWriteGateAsync(string tenantId, string sessionId, CancellationToken ct)
    {
        var gate = (int)((uint)HashCode.Combine(tenantId, sessionId) % (uint)WriteGates.Length);
        await WriteGates[gate].WaitAsync(ct);
        return gate;
    }

    /// <summary>
    /// Starts the warm-store write of <paramref name="session"/> after the previous one of its gate. Call it while holding the
    /// gate. The write does not take the request's cancellation token: it outlives the request.
    /// </summary>
    private Task<bool> EnqueueWarmWrite(int gate, StoredSession session)
    {
        var write = WriteAfterAsync(LastWarmWrites[gate], session);
        LastWarmWrites[gate] = write;
        RunningWarmWrites[gate].RemoveAll(w => w.Write.IsCompleted);
        RunningWarmWrites[gate].Add((session.TenantId, session.SessionId, write));
        return write;
    }

    /// <summary>
    /// Writes <paramref name="session"/> once <paramref name="previous"/> ended. The deleted marker is always asked for; one that
    /// cannot be read counts as not set.
    /// </summary>
    private async Task<bool> WriteAfterAsync(Task previous, StoredSession session)
    {
        await CompletesInTimeAsync(previous, CancellationToken.None);
        var taken = false;
        var kept = await DeletedSessionMarker.WriteUnlessDeletedAsync(
            _cache, _logger, session.TenantId, session.SessionId,
            write: async () => taken = await UpsertToCosmosAsync(session, CancellationToken.None),
            takeBack: () => DeleteFromCosmosAsync(session.TenantId, session.SessionId, CancellationToken.None));
        return taken && kept;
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
            //
            // Opening a document gives it a session, which is no chat until something is in it. Left out here, so that the
            // limit counts chats only. A null is not stored (AiPersistenceModule), so IS_DEFINED tells whether there is a value.
            var query = new QueryDefinition(
                "SELECT TOP @limit c.id, c.sessionId, c.lastActivity, c.conversationSummary, " +
                "c.entityRefs, c.messages[0].content AS firstMessage, c.title, " +
                "ARRAY_LENGTH(c.messages) AS messageCount, c.tabs " +
                "FROM c WHERE c.tenantId = @tenantId AND c.ownerOid = @ownerOid " +
                "AND (NOT IS_DEFINED(c.documentId) OR IS_DEFINED(c.title) OR ARRAY_LENGTH(c.messages) > 0 " +
                "OR ARRAY_LENGTH(c.tabs) > 0 OR ARRAY_LENGTH(c.outputs) > 0 OR ARRAY_LENGTH(c.uploadedFiles) > 0) " +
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
    /// FR-D7 (DI-01) — joins the general titles of the session's persisted workspace tabs (e.g.
    /// "Email · Compose") for the History row's tab summary. The title comes from the tab's widget type
    /// (<see cref="SessionTabContentRules.TitleOf"/>), whatever title is stored with it; a type without a row is
    /// left out. Empty/absent tabs → null (client omits the segment; never renders "undefined").
    /// </summary>
    private static string? BuildTabSummary(List<StoredWorkspaceTab>? tabs)
    {
        if (tabs is not { Count: > 0 })
        {
            return null;
        }

        var names = tabs
            .Select(t => SessionTabContentRules.TitleOf(t.WidgetType))
            .OfType<string>()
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
    private async Task<bool> UpsertToCosmosAsync(StoredSession session, CancellationToken ct)
    {
        try
        {
            var container = GetContainer();
            await container.UpsertItemAsync(
                item: session,
                partitionKey: new PartitionKey(session.TenantId),
                cancellationToken: ct);
            return true;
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
            return false;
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
