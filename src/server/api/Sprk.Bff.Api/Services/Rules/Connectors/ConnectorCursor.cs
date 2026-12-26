using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// What a connector has already handed to the intake for one watched right under one office number (<see cref="WatchedAsset.FeedKey"/>).
/// </summary>
/// <param name="Since">The oldest office date this right is watched from, fixed by the first poll. Older events are never submitted.</param>
/// <param name="Seen">The keys (<c>code|yyyyMMdd</c>) of the events the intake has taken. A set, not a high-water date: the office can record an
/// event later with an earlier date, and an event that was skipped (unreadable, unmapped, refused) stays new until it is taken.</param>
internal sealed record ConnectorCursor(DateOnly Since, IReadOnlyList<string> Seen);

/// <summary>Where a connector's run stands between runs.</summary>
/// <param name="ResumeAfter">The last right tried by a run that did not get round them all; the next run starts after it. Null: from the start.</param>
/// <param name="NotBefore">The office asked for no request before this time (429). Null: no wait.</param>
internal sealed record ConnectorRunState(Guid? ResumeAfter, DateTimeOffset? NotBefore);

/// <summary>An office code the signal map does not place, as the connector has met it. No right and no number.</summary>
/// <param name="Code">The office's code.</param>
/// <param name="Count">Events with the code, each counted once.</param>
/// <param name="FirstSeen">The day a run first met it.</param>
/// <param name="LastSeen">The day a run last met it.</param>
/// <param name="Scopes">The kinds of right (<c>IpType|FilingTypeCode</c>) it was not placed for.</param>
internal sealed record UnmappedCode(string Code, int Count, DateOnly FirstSeen, DateOnly LastSeen, IReadOnlyList<string> Scopes);

/// <summary>
/// spaarke-rules-engine-r1 task 502: the cursors of the office connectors (ODP; task 503 TSDR reuses it), in the distributed cache with no
/// expiry. No Dataverse column or table.
/// </summary>
/// <remarks>
/// <para><b>Losing a cursor is safe, not free.</b> A flushed cache (or the in-process cache of a host with Redis off, on restart) starts each
/// right's window again. Events are resubmitted with the same source reference and candidate key, so the intake creates nothing new; only
/// events older than the new window would not be offered again.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>RecordSyncJob</c>'s watermark in the distributed cache and the
/// per-instance job cursors (<c>SecureRootInheritanceJob</c>). (2) Extension: a per-instance cursor is lost on every restart and a connector
/// cursor must survive one; the store is <see cref="ITenantCache"/> itself, this only names the keys. (3) Cost of doing nothing: every poll
/// resubmits each right's whole history.</para>
/// </remarks>
internal sealed class ConnectorCursorStore
{
    internal const string Resource = "rules-connector-cursor";
    internal const int Version = 1;

    private readonly ITenantCache _cache;

    public ConnectorCursorStore(ITenantCache cache) => _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    // One stamp is one customer environment: the engine's own key for "this environment" (EvaluateActionJobHandler.TenantKey).
    private static string Tenant => EvaluateActionJobHandler.TenantKey;

    internal Task<ConnectorCursor?> ReadAsync(string connectorId, WatchedAsset asset, CancellationToken ct) =>
        _cache.GetAsync<ConnectorCursor>(Tenant, Resource, RightKey(connectorId, asset), Version, ct: ct);

    internal Task WriteAsync(string connectorId, WatchedAsset asset, ConnectorCursor cursor, CancellationToken ct) =>
        _cache.SetAsync(Tenant, Resource, RightKey(connectorId, asset), Version, cursor, ct: ct);

    internal async Task<ConnectorRunState> ReadRunStateAsync(string connectorId, CancellationToken ct) =>
        await _cache.GetAsync<ConnectorRunState>(Tenant, Resource, RunKey(connectorId), Version, ct: ct).ConfigureAwait(false)
        ?? new ConnectorRunState(null, null);

    internal Task WriteRunStateAsync(string connectorId, ConnectorRunState state, CancellationToken ct) =>
        _cache.SetAsync(Tenant, Resource, RunKey(connectorId), Version, state, ct: ct);

    /// <summary>The connector's unmapped codes: what content curation has to place.</summary>
    internal async Task<IReadOnlyList<UnmappedCode>> ReadUnmappedAsync(string connectorId, CancellationToken ct) =>
        await _cache.GetAsync<List<UnmappedCode>>(Tenant, Resource, UnmappedKey(connectorId), Version, ct: ct).ConfigureAwait(false) ?? [];

    internal Task WriteUnmappedAsync(string connectorId, List<UnmappedCode> codes, CancellationToken ct) =>
        _cache.SetAsync(Tenant, Resource, UnmappedKey(connectorId), Version, codes, ct: ct);

    /// <summary>The keys of a right's unplaced events already counted in the unmapped list.</summary>
    internal async Task<IReadOnlyList<string>> ReadCountedAsync(string connectorId, WatchedAsset asset, CancellationToken ct) =>
        await _cache.GetAsync<List<string>>(Tenant, Resource, CountedKey(connectorId, asset), Version, ct: ct).ConfigureAwait(false) ?? [];

    internal Task WriteCountedAsync(string connectorId, WatchedAsset asset, List<string> keys, CancellationToken ct) =>
        _cache.SetAsync(Tenant, Resource, CountedKey(connectorId, asset), Version, keys, ct: ct);

    private static string UnmappedKey(string connectorId) => $"{connectorId}:unmapped";

    private static string CountedKey(string connectorId, WatchedAsset asset) => $"{connectorId}:counted:{asset.FeedKey}";

    private static string RightKey(string connectorId, WatchedAsset asset) => $"{connectorId}:right:{asset.FeedKey}";

    private static string RunKey(string connectorId) => $"{connectorId}:run";
}
