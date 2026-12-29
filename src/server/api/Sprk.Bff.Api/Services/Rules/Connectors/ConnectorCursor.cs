using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// What a connector has already handed to the intake for one watched right under one office number.
/// </summary>
/// <param name="NumberHash">The number it was kept for (<see cref="WatchedAsset.NumberHash"/>). For another number of the right it does not count.</param>
/// <param name="Since">The oldest office date this right is watched from, fixed by the first poll. Older events are never submitted.</param>
/// <param name="Seen">The keys (<see cref="OfficeEvent.Key"/>) of the events the intake has taken. A set, not a high-water date: the office can record an
/// event later with an earlier date, and an event that was skipped (unreadable, unmapped, refused) stays new until it is taken.</param>
internal sealed record ConnectorCursor(string NumberHash, DateOnly Since, IReadOnlyList<string> Seen);

/// <summary>A right's unplaced events already counted in the unmapped list, under one office number.</summary>
internal sealed record ConnectorCounted(string NumberHash, IReadOnlyList<string> Keys);

/// <summary>Where a connector's run stands between runs.</summary>
/// <param name="ResumeAfter">The last right tried by a run that did not get round them all; the next run starts after it. Null: from the start.</param>
/// <param name="NotBefore">The office asked for no request before this time (429). Null: no wait.</param>
internal sealed record ConnectorRunState(Guid? ResumeAfter, DateTimeOffset? NotBefore);

/// <summary>A right whose office answer could not be written. No number and no reason.</summary>
/// <param name="RightId">The right.</param>
/// <param name="NumberHash">The number that was asked about (<see cref="WatchedAsset.NumberHash"/>). For another number of the right the entry does not count.</param>
/// <param name="Since">The day it first happened, since the right's last written answer. A right with no cursor yet is watched from this day's window on.</param>
internal sealed record ConnectorUnwritten(Guid RightId, string NumberHash, DateOnly Since);

/// <summary>An office code the signal map does not place, as the connector has met it. No right and no number.</summary>
/// <param name="Code">The office's code.</param>
/// <param name="Count">Events with the code, each counted once while its right keeps its number.</param>
/// <param name="FirstSeen">The day a run first met it.</param>
/// <param name="LastSeen">The day a run last met it.</param>
/// <param name="Scopes">The kinds of right (<c>IpType|FilingTypeCode</c>) it was not placed for.</param>
internal sealed record UnmappedCode(string Code, int Count, DateOnly FirstSeen, DateOnly LastSeen, IReadOnlyList<string> Scopes);

/// <summary>
/// spaarke-rules-engine-r1 task 502: the cursors of the office connectors (ODP, and TSDR by task 503), in the distributed cache with no
/// expiry. No Dataverse column or table.
/// </summary>
/// <remarks>
/// <para><b>Keys.</b> A right's entries are kept under its id, and the number's hash is inside the value: a cache key can appear in a log. A
/// right whose number is corrected starts a new window, and so does one whose number is set back; what was taken before is recognised by its
/// source reference.</para>
/// <para><b>Losing a cursor is safe, not free.</b> A flushed cache (or the in-process cache of a host with Redis off, on restart) starts each
/// right's window again. Events are resubmitted with the same source reference and candidate key, so the intake creates nothing new; only
/// events older than the new window would not be offered again.</para>
/// <para><b>Answers that could not be written.</b> One list per connector of the rights concerned (<see cref="ReadUnwrittenAsync"/>), with the day it first
/// happened, so that a right that waits for long is shown (<c>ReviewQueueService</c>) and its first window does not move on while it waits. It holds no number (its
/// hash only) and no reason, and at most <see cref="MaxUnwrittenListed"/> rights. Losing the cache starts each right's time again.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>RecordSyncJob</c>'s watermark in the distributed cache and the
/// per-instance job cursors (<c>SecureRootInheritanceJob</c>). (2) Extension: a per-instance cursor is lost on every restart and a connector
/// cursor must survive one; the store is <see cref="ITenantCache"/> itself, this only names the keys. (3) Cost of doing nothing: every poll
/// resubmits each right's whole history.</para>
/// </remarks>
internal sealed class ConnectorCursorStore
{
    internal const string Resource = "rules-connector-cursor";
    internal const int Version = 1;

    /// <summary>The most rights a connector's list of answers that could not be written holds; the oldest stay. A list of this length may have left rights out.</summary>
    internal const int MaxUnwrittenListed = 2_000;

    private readonly ITenantCache _cache;

    public ConnectorCursorStore(ITenantCache cache) => _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    // One stamp is one customer environment: the engine's own key for "this environment" (EvaluateActionJobHandler.TenantKey).
    private static string Tenant => EvaluateActionJobHandler.TenantKey;

    /// <summary>The right's cursor for its present number, or null when there is none.</summary>
    internal async Task<ConnectorCursor?> ReadAsync(string connectorId, WatchedAsset asset, CancellationToken ct) =>
        await _cache.GetAsync<ConnectorCursor>(Tenant, Resource, RightKey(connectorId, asset), Version, ct: ct).ConfigureAwait(false) is { } cursor
            && cursor.NumberHash == asset.NumberHash
            ? cursor
            : null;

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
        await _cache.GetAsync<ConnectorCounted>(Tenant, Resource, CountedKey(connectorId, asset), Version, ct: ct).ConfigureAwait(false) is { } counted
            && counted.NumberHash == asset.NumberHash
            ? counted.Keys
            : [];

    internal Task WriteCountedAsync(string connectorId, WatchedAsset asset, List<string> keys, CancellationToken ct) =>
        _cache.SetAsync(Tenant, Resource, CountedKey(connectorId, asset), Version, new ConnectorCounted(asset.NumberHash, keys), ct: ct);

    /// <summary>The connector's rights whose answer could not be written, oldest first.</summary>
    internal async Task<IReadOnlyList<ConnectorUnwritten>> ReadUnwrittenAsync(string connectorId, CancellationToken ct) =>
        await _cache.GetAsync<List<ConnectorUnwritten>>(Tenant, Resource, UnwrittenKey(connectorId), Version, ct: ct).ConfigureAwait(false) ?? [];

    internal Task WriteUnwrittenAsync(string connectorId, List<ConnectorUnwritten> rights, CancellationToken ct) =>
        _cache.SetAsync(Tenant, Resource, UnwrittenKey(connectorId), Version, rights, ct: ct);

    private static string UnwrittenKey(string connectorId) => $"{connectorId}:unwritten";

    private static string UnmappedKey(string connectorId) => $"{connectorId}:unmapped";

    private static string CountedKey(string connectorId, WatchedAsset asset) => $"{connectorId}:counted:{asset.RightId:N}";

    private static string RightKey(string connectorId, WatchedAsset asset) => $"{connectorId}:right:{asset.RightId:N}";

    private static string RunKey(string connectorId) => $"{connectorId}:run";
}
