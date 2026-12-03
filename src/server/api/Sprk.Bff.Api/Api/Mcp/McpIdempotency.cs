using System.Security.Cryptography;
using System.Text;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;

namespace Sprk.Bff.Api.Api.Mcp;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 031 (spec NFR-06; verifier fix round, F2: one retry helper).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: ITenantCache, and IdempotencyFilter's lock (an endpoint filter bound to HTTP POST and the X-Idempotency-Key
//     header, so a tool cannot use it). This helper is the same store and the same lock for a tool call.
//   Extension: it holds the one copy of what StartAnalysisTool had inline (key hash, input fingerprint, read, lock, remember, unlock),
//     so tasks 030 and 036 call it instead of copying it.
//   Cost of doing nothing: each model-callable write would carry its own copy of the retry logic and its own bugs (task 031's review found
//     four in the first copy).
// =====================================================================================================================

/// <summary>What a retry key keeps: the fingerprint of the inputs that wrote, so the same key with different inputs is refused.</summary>
internal interface IMcpRetryEntry
{
    string Fingerprint { get; }

    /// <summary>
    /// <c>true</c> for the PENDING entry a fail-closed call stores before it runs (see <see cref="McpIdempotency"/>, "Pending entry"):
    /// the write may be in flight or may have happened. Every other entry is a finished call's (the default).
    /// </summary>
    bool IsPending => false;
}

/// <summary>Where one tool keeps its retry entries and in-flight locks in <see cref="ITenantCache"/>, and the name its log lines carry.</summary>
internal sealed record McpIdempotencyScope(string ToolName, string RetryResource, string LockResource);

/// <summary>
/// The retry key of a model-callable reversible write (NFR-06; <see cref="McpToolAuthorization.IdempotencyKeyArgument"/>): one place for the
/// key's hash, the inputs' fingerprint, the stored entry, the in-flight lock and the order they run in.
/// </summary>
/// <remarks>
/// <para><b>What it does.</b> <see cref="RunOnceAsync{TEntry}"/> runs the write at most once per caller and key. Per tenant (<c>tid</c>), per
/// caller (<c>oid</c>) and key, the first successful write's <typeparamref name="TEntry"/> is kept for 24 hours with a fingerprint of the
/// inputs: the same key with the same inputs replays that entry without a second write; the same key with different inputs is refused
/// (<see cref="KeyReused"/>); a start still in progress under the key is refused with "try again shortly" (<see cref="KeyInProgress"/>). Only
/// a successful write is kept, so a refused call can be retried with the same key. The cache id is <c>{oid}:{SHA-256 of the key}</c>
/// under <c>tenant:{tid}:{resource}</c>: the key itself is never stored or logged, and caller B's key "k" is not caller A's.</para>
/// <para><b>Order.</b> read the entry, take the lock, read the entry AGAIN (a call that read before the first finished, then took the lock
/// after the first released it, replays instead of writing twice), run, store the entry, release the lock. The entry is stored and the lock
/// released with <see cref="CancellationToken.None"/>: a call whose caller has gone away has already written, and must still leave the key.</para>
/// <para><b>The lock is atomic (#3231, D-040-1).</b> It is taken with <see cref="ITenantCache.TrySetIfAbsentAsync{T}"/> (Redis: a
/// conditional transaction; in-process: one step under a semaphore), as <c>IdempotencyFilter</c>'s is: of two calls with the same key
/// that arrive within one round trip, exactly one takes it and the other is refused with <see cref="KeyInProgress"/>. (Before #3231 it
/// was get-then-set, and both could pass it and both write.)</para>
/// <para><b>Only the holder releases the lock (#3231).</b> The lock holds a token new to each call, and is released with
/// <see cref="ITenantCache.RemoveIfValueAsync{T}"/>: deleted only while it still holds that call's token, and only by a call that
/// took it. A call whose lock expired (it ran longer than the lock duration) does not delete the lock a later call took, and a
/// fail-open call that never took the lock releases nothing. A lapse is logged as a warning, not silent.</para>
/// <para><b>Lock duration.</b> <see cref="LockDuration"/> (2 minutes) by default. A write that must never run twice and can run
/// longer passes <c>lockDuration</c> above its own bound (its timeout plus anything it does after the point of no return), so its
/// lock cannot lapse while it is in flight. The lock is not used to cancel the write: past the point of no return (an email has
/// gone out) cancelling cannot undo it.</para>
/// <para><b>A cache fault.</b> By default it fails OPEN, as <c>IdempotencyFilter</c> does: a failed read or lock runs the write anyway,
/// so a cache outage can let a retry write twice. A write that must never happen twice (<c>spaarke_send_email</c>, D-040-1) passes
/// <c>failClosed: true</c>: a failed read or lock BEFORE the write refuses the call with <see cref="Unavailable"/> (503, "try again with
/// the same key") and nothing runs. A failed remember AFTER the write cannot un-write it, so in either mode the write's own result is
/// returned and a warning is logged (fail open: that key's retry may then write again; fail closed: the pending entry stays, below).</para>
/// <para><b>Pending entry (fail closed only).</b> Without it, "one write per key" rested on the lock outliving every step after the
/// write, and a process that died between the write and the remember lost the key. So a fail-closed call, once it holds the lock and
/// the re-read found nothing, stores the caller's PENDING entry (<c>pendingEntry</c>, <see cref="IMcpRetryEntry.IsPending"/>; kept for
/// <see cref="RetryWindow"/>) BEFORE it runs; if that store fails the call is refused with <see cref="Unavailable"/> and nothing runs.
/// When the run returns, its entry overwrites the pending one, or, when it returns none (a definite "did not write"), the pending entry
/// is removed (compare-and-delete). A run that throws leaves it: its outcome is unknown. A later call that finds a pending entry with
/// its own fingerprint answers <see cref="KeyInProgress"/> while the lock is held, and once the lock is gone (the process died, or the
/// lock lapsed) it takes the lock and replays the pending entry (the caller's "may have written" answer), never a new run; a different
/// fingerprint is <see cref="KeyReused"/>. So a remember that fails after the write leaves the pending entry, and a retry never writes
/// twice. Fail-open callers store no pending entry.</para>
/// <para><b>A lock fault.</b> A lock whose set committed but whose reply was lost would hold the key until it expires. The lock token is
/// new to each call, so a call whose lock faulted removes it by compare-and-delete (best effort): before refusing (fail closed), or
/// when it finishes (fail open). It can only ever delete its own.</para>
/// </remarks>
internal static class McpIdempotency
{
    /// <summary>How long a successful write answers its retry key.</summary>
    internal static readonly TimeSpan RetryWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// How long an in-flight call holds its key by default (a crashed call's lock expires). A call that can run longer passes its
    /// own <c>lockDuration</c> to <see cref="RunOnceAsync{TEntry}"/>.
    /// </summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(2);

    /// <summary>The <c>reasonCode</c> of a retry key reused with different inputs: this host's own.</summary>
    internal const string KeyReusedReasonCode = "mcp.idempotency_key_reused";

    /// <summary>The <c>reasonCode</c> of a retry key whose first call has not finished: this host's own.</summary>
    internal const string KeyInProgressReasonCode = "mcp.idempotency_in_progress";

    /// <summary>
    /// The <c>reasonCode</c> of a fail-closed call refused because its retry key could not be read or reserved (a cache fault): this
    /// host's own. Nothing ran; the same key may be retried.
    /// </summary>
    internal const string UnavailableReasonCode = "mcp.idempotency_unavailable";

    /// <summary>The cache version of retry entries and locks (internal so tests read stored entries under the real version).</summary>
    internal const int CacheVersion = 1;

    internal static McpToolError KeyReused { get; } = new(
        KeyReusedReasonCode,
        $"This {McpToolAuthorization.IdempotencyKeyArgument} was already used for a different request. Use a new {McpToolAuthorization.IdempotencyKeyArgument} for a new request.",
        StatusCodes.Status409Conflict);

    internal static McpToolError KeyInProgress { get; } = new(
        KeyInProgressReasonCode,
        $"A request with this {McpToolAuthorization.IdempotencyKeyArgument} may still be in progress, so nothing new was started. Try again shortly with the same {McpToolAuthorization.IdempotencyKeyArgument}.",
        StatusCodes.Status409Conflict);

    internal static McpToolError Unavailable { get; } = new(
        UnavailableReasonCode,
        $"This {McpToolAuthorization.IdempotencyKeyArgument} could not be checked just now, so nothing was done. Try again with the same {McpToolAuthorization.IdempotencyKeyArgument}.",
        StatusCodes.Status503ServiceUnavailable);

    /// <summary>The tenant the key lives under: the token's <c>tid</c> (<c>IdempotencyFilter</c>'s rule).</summary>
    internal static string TenantOf(HttpContext http)
    {
        var tid = http.User.FindFirst("tid")?.Value ?? http.User.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
        return string.IsNullOrWhiteSpace(tid) ? "anonymous" : tid;
    }

    /// <summary>The cache id of a key: the caller's oid and a hash of the key (the key itself is never stored or logged).</summary>
    internal static string RetryIdOf(HttpContext http, string idempotencyKey) =>
        $"{CallerResolution.ResolveObjectId(http.User)}:{Hash(idempotencyKey)}";

    /// <summary>The inputs a retry must repeat, as one hash: the parts joined with <c>|</c>.</summary>
    internal static string FingerprintOf(params string[] parts) => Hash(string.Join('|', parts));

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>
    /// Runs <paramref name="run"/> at most once for this caller and <paramref name="idempotencyKey"/> (see the class remarks).
    /// <paramref name="replay"/> turns an earlier entry into the result (called only when its fingerprint equals
    /// <paramref name="fingerprint"/>); <paramref name="run"/> returns the call's result and, when it wrote, the entry to keep (<c>null</c>
    /// keeps nothing, so a refused or failed call can be retried). <paramref name="failClosed"/> (default <c>false</c>, fail open):
    /// when <c>true</c>, a cache fault reading or locking the key refuses the call with <see cref="Unavailable"/> and nothing runs.
    /// <paramref name="lockDuration"/> (default <see cref="LockDuration"/>): how long the in-flight lock lives; a call that can run
    /// longer sets it above its own bound. <paramref name="pendingEntry"/>: required when <paramref name="failClosed"/> and refused
    /// otherwise; the entry (<see cref="IMcpRetryEntry.IsPending"/> <c>true</c>, the same fingerprint) stored before
    /// <paramref name="run"/> (class remarks, "Pending entry"). <paramref name="replay"/> is also given a pending entry whose writer
    /// is gone, and answers it as "may have written".
    /// </summary>
    internal static async Task<CallToolResult> RunOnceAsync<TEntry>(
        McpIdempotencyScope scope,
        ITenantCache cache,
        HttpContext http,
        string idempotencyKey,
        string fingerprint,
        Func<TEntry, CallToolResult> replay,
        Func<Task<(CallToolResult Result, TEntry? Entry)>> run,
        ILogger logger,
        CancellationToken cancellationToken,
        bool failClosed = false,
        TimeSpan? lockDuration = null,
        Func<TEntry>? pendingEntry = null)
        where TEntry : class, IMcpRetryEntry
    {
        var lockTtl = lockDuration ?? LockDuration;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockTtl, TimeSpan.Zero, nameof(lockDuration));
        if (failClosed != pendingEntry is not null)
        {
            throw new ArgumentException(
                "A fail-closed call supplies a pending entry, and a fail-open call does not.", nameof(pendingEntry));
        }

        var tenantId = TenantOf(http);
        var retryId = RetryIdOf(http, idempotencyKey);

        bool SameInputs(TEntry earlier) => string.Equals(earlier.Fingerprint, fingerprint, StringComparison.Ordinal);

        CallToolResult Answer(TEntry earlier) =>
            SameInputs(earlier) ? replay(earlier) : McpToolResults.FromError(KeyReused, http.TraceIdentifier);

        CallToolResult Refuse(string step)
        {
            logger.LogWarning("MCP tool {ToolName}: the retry-key {Step} failed; the call is refused and nothing ran (fail closed).", scope.ToolName, step);
            return McpToolResults.FromError(Unavailable, http.TraceIdentifier);
        }

        // 1. A call this caller already made with this key: the same inputs replay it; different inputs are refused. A PENDING entry
        //    with the same inputs is a call that may still be running: the lock below says whether it is (409) or is gone (replay).
        var (earlierEntry, readFaulted) = await ReadAsync<TEntry>(cache, scope, tenantId, retryId, failClosed, logger, cancellationToken);
        if (readFaulted && failClosed)
        {
            return Refuse("read");
        }

        if (earlierEntry is not null && !(earlierEntry.IsPending && SameInputs(earlierEntry)))
        {
            return Answer(earlierEntry);
        }

        // 2. One call per key at a time: an atomic set-if-absent (#3231). A cache fault fails open unless failClosed. The lock holds
        //    a token new to this call, so only this call can release it (#3231).
        var lockToken = Guid.NewGuid().ToString("N");
        var lockOutcome = await TryLockAsync(cache, scope, tenantId, retryId, lockToken, lockTtl, failClosed, logger, cancellationToken);
        if (lockOutcome == LockOutcome.Held)
        {
            return McpToolResults.FromError(KeyInProgress, http.TraceIdentifier);
        }

        if (lockOutcome == LockOutcome.Faulted && failClosed)
        {
            // The set may have committed though its reply was lost: free this call's own token so it does not hold the key.
            await RemoveOrphanedLockAsync(cache, scope, tenantId, retryId, lockToken, logger);
            return Refuse("lock");
        }

        try
        {
            // 3. Read again now the lock is ours: a call that read before the first one finished, and locked after it released,
            //    replays instead of writing a second time. A pending entry found while this call holds the lock is one whose writer
            //    is gone (it died, or its lock lapsed): it may have written, so it is replayed, never run again.
            var (finishedMeanwhile, rereadFaulted) = await ReadAsync<TEntry>(cache, scope, tenantId, retryId, failClosed, logger, cancellationToken);
            if (rereadFaulted && failClosed)
            {
                return Refuse("read");
            }

            if (finishedMeanwhile is not null)
            {
                return Answer(finishedMeanwhile);
            }

            // 4. Fail closed: the pending entry is stored BEFORE the write, so the key outlives this process and this lock.
            TEntry? pending = null;
            if (pendingEntry is not null)
            {
                pending = pendingEntry();
                if (!pending.IsPending || !SameInputs(pending))
                {
                    throw new InvalidOperationException("The pending entry must be pending and carry the call's fingerprint.");
                }

                if (!await TryStorePendingAsync(cache, scope, tenantId, retryId, pending, logger))
                {
                    return Refuse("pending-entry write");
                }
            }

            var (result, entry) = await run();
            if (entry is not null)
            {
                // After the write: a fault here cannot un-write it, so the write's result is returned in either mode (fail closed: the
                // pending entry stays, and a retry answers "may have written").
                await RememberAsync(cache, scope, tenantId, retryId, entry, logger);
            }
            else if (pending is not null)
            {
                // A definite "did not write": the key is free again.
                await ForgetPendingAsync(cache, scope, tenantId, retryId, pending, logger);
            }

            return result;
        }
        finally
        {
            // Only a call that took the lock releases it: a fail-open call whose lock faulted may be running beside the holder, and
            // must not delete it. Its own lock, if the set committed though the reply was lost, is removed by compare-and-delete.
            if (lockOutcome == LockOutcome.Taken)
            {
                await UnlockAsync(cache, scope, tenantId, retryId, lockToken, lockTtl, logger);
            }
            else if (lockOutcome == LockOutcome.Faulted)
            {
                await RemoveOrphanedLockAsync(cache, scope, tenantId, retryId, lockToken, logger);
            }
        }
    }

    /// <summary>
    /// The replay of a FINISHED call this caller already made with <paramref name="idempotencyKey"/> and the same inputs, or <c>null</c>.
    /// It reads the same entry <see cref="RunOnceAsync{TEntry}"/> does (the token's <c>tid</c>, the caller's <c>oid</c> and the key's
    /// hash, <see cref="CacheVersion"/>), so one caller never sees another caller's entry. <c>null</c> when there is no entry, the entry
    /// is PENDING (its call may still be running: <see cref="RunOnceAsync{TEntry}"/>'s lock decides), its fingerprint differs
    /// (<see cref="RunOnceAsync{TEntry}"/> answers <see cref="KeyReused"/>), or the read faulted (logged; <see cref="RunOnceAsync{TEntry}"/>
    /// reads again under its own fault mode). For a write whose checks before <see cref="RunOnceAsync{TEntry}"/> must not stand between a
    /// retry and the result it already has (<c>spaarke_send_email</c>, #3534: a sent email's retry replays even when its authorization
    /// would now fault or refuse).
    /// </summary>
    internal static async Task<CallToolResult?> TryReplayFinishedAsync<TEntry>(
        McpIdempotencyScope scope,
        ITenantCache cache,
        HttpContext http,
        string idempotencyKey,
        string fingerprint,
        Func<TEntry, CallToolResult> replay,
        ILogger logger,
        CancellationToken cancellationToken)
        where TEntry : class, IMcpRetryEntry
    {
        TEntry? earlier;
        try
        {
            earlier = await cache.GetAsync<TEntry>(TenantOf(http), scope.RetryResource, RetryIdOf(http, idempotencyKey), CacheVersion, ct: cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the early retry-key read failed ({ExceptionType}); continuing with the full checks.",
                scope.ToolName, ex.GetType().Name);
            return null;
        }

        return earlier is { IsPending: false } && string.Equals(earlier.Fingerprint, fingerprint, StringComparison.Ordinal)
            ? replay(earlier)
            : null;
    }

    private enum LockOutcome
    {
        Taken,
        Held,
        Faulted,
    }

    private static async Task<(TEntry? Entry, bool Faulted)> ReadAsync<TEntry>(
        ITenantCache cache, McpIdempotencyScope scope, string tenantId, string retryId, bool failClosed, ILogger logger, CancellationToken ct)
        where TEntry : class
    {
        try
        {
            return (await cache.GetAsync<TEntry>(tenantId, scope.RetryResource, retryId, CacheVersion, ct: ct), false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the retry-key read failed ({ExceptionType}); {Consequence}.",
                scope.ToolName, ex.GetType().Name, failClosed ? "refusing the call" : "running without it");
            return (null, true);
        }
    }

    private static async Task<LockOutcome> TryLockAsync(
        ITenantCache cache,
        McpIdempotencyScope scope,
        string tenantId,
        string retryId,
        string lockToken,
        TimeSpan lockTtl,
        bool failClosed,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            // Atomic (#3231): of two calls racing for one key, exactly one creates the lock entry.
            return await cache.TrySetIfAbsentAsync(tenantId, scope.LockResource, retryId, CacheVersion, value: lockToken, ttl: lockTtl, ct: ct)
                ? LockOutcome.Taken
                : LockOutcome.Held;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the retry-key lock failed ({ExceptionType}); {Consequence}.",
                scope.ToolName, ex.GetType().Name, failClosed ? "refusing the call" : "running without it");
            return LockOutcome.Faulted;
        }
    }

    private static async Task RememberAsync<TEntry>(
        ITenantCache cache, McpIdempotencyScope scope, string tenantId, string retryId, TEntry entry, ILogger logger)
    {
        try
        {
            // Not the caller's token (as UnlockAsync): the write has happened, so a caller who goes away now must still leave the
            // key behind, or the model's retry writes a second time.
            await cache.SetAsync(tenantId, scope.RetryResource, retryId, CacheVersion, value: entry, ttl: RetryWindow, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the retry-key write failed after the call ran ({ExceptionType}); its result is returned, and a retry with this key may run it again.",
                scope.ToolName, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Stores the pending entry before a fail-closed write; <c>false</c> when the store faulted (the call is then refused). On
    /// <see cref="CancellationToken.None"/>, so a caller going away cannot leave a half-known store; a store that faulted but may have
    /// committed is removed again (compare-and-delete), so a call that never ran does not leave its key reading "may have written".
    /// </summary>
    private static async Task<bool> TryStorePendingAsync<TEntry>(
        ITenantCache cache, McpIdempotencyScope scope, string tenantId, string retryId, TEntry pending, ILogger logger)
    {
        try
        {
            await cache.SetAsync(tenantId, scope.RetryResource, retryId, CacheVersion, value: pending, ttl: RetryWindow, ct: CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the pending retry entry could not be stored ({ExceptionType}); refusing the call.",
                scope.ToolName, ex.GetType().Name);
            await ForgetPendingAsync(cache, scope, tenantId, retryId, pending, logger);
            return false;
        }
    }

    /// <summary>
    /// Removes this call's pending entry (compare-and-delete: only while it still holds exactly that entry), best effort. A fault leaves
    /// it, so the key answers "may have written" until <see cref="RetryWindow"/> ends: the safe side for a write that must not repeat.
    /// </summary>
    private static async Task ForgetPendingAsync<TEntry>(
        ITenantCache cache, McpIdempotencyScope scope, string tenantId, string retryId, TEntry pending, ILogger logger)
    {
        try
        {
            await cache.RemoveIfValueAsync(tenantId, scope.RetryResource, retryId, CacheVersion, expected: pending, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "MCP tool {ToolName}: the pending retry entry could not be removed ({ExceptionType}); the key answers as possibly written until it expires.",
                scope.ToolName, ex.GetType().Name);
        }
    }

    /// <summary>
    /// After a lock attempt that faulted: removes the lock only if it holds this call's token (the set committed though its reply was
    /// lost). The token is new to this call, so this never deletes another call's lock. Best effort; a fault is logged and the lock expires.
    /// </summary>
    private static async Task RemoveOrphanedLockAsync(
        ITenantCache cache, McpIdempotencyScope scope, string tenantId, string retryId, string lockToken, ILogger logger)
    {
        try
        {
            await cache.RemoveIfValueAsync(tenantId, scope.LockResource, retryId, CacheVersion, expected: lockToken, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogDebug("MCP tool {ToolName}: removing a possibly orphaned retry-key lock failed ({ExceptionType}).", scope.ToolName, ex.GetType().Name);
        }
    }

    private static async Task UnlockAsync(
        ITenantCache cache, McpIdempotencyScope scope, string tenantId, string retryId, string lockToken, TimeSpan lockTtl, ILogger logger)
    {
        try
        {
            // Not the caller's token: a call that is going away still frees its key (the lock would expire anyway).
            // Compare-and-delete (#3231): removed only while it still holds this call's token.
            if (!await cache.RemoveIfValueAsync(tenantId, scope.LockResource, retryId, CacheVersion, expected: lockToken, ct: CancellationToken.None))
            {
                logger.LogWarning(
                    "MCP tool {ToolName}: the retry-key lock had expired before the call finished (it ran longer than {LockDuration}); another call with this key may have run meanwhile. Its current holder's lock was left in place.",
                    scope.ToolName, lockTtl);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("MCP tool {ToolName}: the retry-key unlock failed ({ExceptionType}).", scope.ToolName, ex.GetType().Name);
        }
    }
}
