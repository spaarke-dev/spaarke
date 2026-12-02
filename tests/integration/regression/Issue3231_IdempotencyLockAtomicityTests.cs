// REGRESSION — GitHub #3231: the idempotency in-flight lock was get-then-set. McpIdempotency.TryLockAsync (the MCP tools' retry key)
// and IdempotencyFilter.TryAcquireLockAsync (X-Idempotency-Key routes) read the lock key and then wrote it, so two requests with one
// key that arrived within one round trip both saw "no lock" and both ran the write (two sprk_analysis rows; a handler run twice).
// Fixed by ITenantCache.TrySetIfAbsentAsync (atomic), used by both. Also covers McpIdempotency's fail-closed mode (D-040-1): a cache
// fault before the write refuses the call and nothing runs; the default stays fail-open.
// Review of #3231 (lock ownership): the lock held the constant "locked" and was released by an unconditional delete, so a call whose
// lock had expired, or a fail-open call that never took it, deleted the current holder's lock. Fixed with a per-call token and
// ITenantCache.RemoveIfValueAsync (compare-and-delete), released only by the call that took the lock.
//
// WHAT RUNS: the production McpIdempotency, IdempotencyFilter and TenantCache over a real MemoryDistributedCache (the in-memory mode
// Development and Testing use). The only stand-in is a gate at the IDistributedCache boundary: it answers a lock-key read with what
// the store held WHEN THE READ WAS MADE, but only once the test opens the gate, so two reads made before either write are reproduced
// exactly (the race window). A TaskCompletionSource drives the overlap; no delays or clocks.

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3231_IdempotencyLockAtomicityTests
{
    private const string TenantId = "tenant-3231";
    private const string Oid = "3231aaaa-0000-4000-8000-000000000001";

    private static readonly McpIdempotencyScope Scope = new("issue3231_tool", "issue3231-retry", "issue3231-lock");

    // ---- McpIdempotency.RunOnceAsync ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task RunOnce_TwoOverlappingCallsWithOneKey_BothReadTheLockBeforeEitherWrites_RunTheWriteOnce()
    {
        var gate = new LockReadGate(NewMemoryCache(), key => key.Contains($":{Scope.LockResource}:", StringComparison.Ordinal));
        var cache = NewTenantCache(gate);
        var write = new GatedWrite();

        var first = RunOnceAsync(cache, "same-key", write);
        await gate.FirstArrival;
        var second = RunOnceAsync(cache, "same-key", write);
        gate.Open();
        await write.FirstStarted;
        write.Release();
        var results = await Task.WhenAll(first, second);

        write.Runs.Should().Be(1, "of two calls racing for one key, exactly one may take the lock");
        results.Count(r => r.IsError != true).Should().Be(1);
        results.Where(r => r.IsError == true).Should().ContainSingle()
            .Which.Should().Match<CallToolResult>(r => ReasonCode(r) == McpIdempotency.KeyInProgressReasonCode);
    }

    [Fact]
    public async Task RunOnce_TwoOverlappingCallsWithDifferentKeys_BothRun()
    {
        var cache = NewTenantCache(NewMemoryCache());
        var write = new GatedWrite();

        var first = RunOnceAsync(cache, "key-one", write);
        var second = RunOnceAsync(cache, "key-two", write);
        await write.BothStarted;
        write.Release();
        var results = await Task.WhenAll(first, second);

        write.Runs.Should().Be(2, "two keys are two writes; neither holds the other's lock");
        results.Should().OnlyContain(r => r.IsError != true);
    }

    [Fact]
    public async Task RunOnce_FailClosed_CacheDown_RefusesWith503Unavailable_AndRunsNothing()
    {
        var cache = NewTenantCache(new ThrowingDistributedCache());
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0, "a fault before the write refuses the call: nothing is sent");
        result.IsError.Should().BeTrue();
        ReasonCode(result).Should().Be(McpIdempotency.UnavailableReasonCode);
        result.StructuredContent!.Value.GetProperty("status").GetInt32().Should().Be(503);
        ((TextContentBlock)result.Content.Single()).Text.Should().Contain("Try again with the same");
    }

    [Fact]
    public async Task RunOnce_FailClosed_OnlyTheLockFaults_RefusesWith503Unavailable_AndRunsNothing()
    {
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(0);
        ReasonCode(result).Should().Be(McpIdempotency.UnavailableReasonCode);
    }

    [Fact]
    public async Task RunOnce_FailClosed_RememberFaultsAfterTheWrite_ReturnsTheWritesResult()
    {
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailSet = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write, failClosed: true);

        write.Runs.Should().Be(1);
        result.IsError.Should().NotBe(true, "the write happened; a failed remember cannot un-run it");
    }

    [Fact]
    public async Task RunOnce_DefaultFailOpen_CacheDown_StillRunsTheWrite()
    {
        var cache = NewTenantCache(new ThrowingDistributedCache());
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write);

        write.Runs.Should().Be(1, "the default (every tool but spaarke_send_email) fails open");
        result.IsError.Should().NotBe(true);
    }

    [Fact]
    public async Task RunOnce_DefaultFailOpen_OnlyTheLockFaults_StillRunsTheWrite()
    {
        var cache = new FaultingTenantCache(NewTenantCache(NewMemoryCache())) { FailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "k", write);

        write.Runs.Should().Be(1);
        result.IsError.Should().NotBe(true);
    }

    // ---- McpIdempotency: only the holder releases the lock (#3231 review) ------------------------------------------------------------
    // The lock held the constant "locked" and was released with an unconditional delete, so a call whose lock had expired (it ran past
    // the lock duration) deleted the lock of the call that took the key after it, and a fail-open call that never took the lock deleted
    // the holder's. Either let a third call with the same key run too. Now the lock holds a per-call token and is released by
    // compare-and-delete, only by a call that took it.

    [Fact]
    public async Task RunOnce_RunOutlivesItsLock_ReleaseLeavesTheNextHoldersLockInPlace()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var slow = new GatedWrite();
        var next = new GatedWrite();

        var first = RunOnceAsync(cache, "same-key", slow);
        await slow.FirstStarted;
        time.Advance(McpIdempotency.LockDuration + TimeSpan.FromSeconds(1));
        var second = RunOnceAsync(cache, "same-key", next);
        await next.FirstStarted;
        var secondsLock = await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "same-key"));

        slow.Release();
        await first;

        secondsLock.Should().NotBeNull("the second call took the key once the first call's lock expired");
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "same-key")))
            .Should().Be(secondsLock, "the first call's release must not delete the lock the second call holds now");

        next.Release();
        await second;
        (await LockHeldAsync(cache, Scope.LockResource, McpIdempotency.RetryIdOf(Caller(), "same-key")))
            .Should().BeNull("the holder releases its own lock");
    }

    [Fact]
    public async Task RunOnce_FailOpen_LockFaulted_ReleasesNothing_AndTheHoldersLockStays()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var retryId = McpIdempotency.RetryIdOf(Caller(), "same-key");
        await inner.SetAsync(TenantId, Scope.LockResource, retryId, 1, "another-calls-token");
        var cache = new FaultingTenantCache(inner) { FailReservation = true };
        var write = GatedWrite.Open();

        var result = await RunOnceAsync(cache, "same-key", write);

        write.Runs.Should().Be(1, "fail open: a lock fault still runs the write");
        result.IsError.Should().NotBe(true);
        cache.Releases.Should().Be(0, "a call that never took the lock has none to release");
        (await LockHeldAsync(inner, Scope.LockResource, retryId)).Should().Be("another-calls-token");
    }

    [Fact]
    public async Task RunOnce_LockDurationGiven_KeyStaysLockedForThatLong_SecondCallIsRefusedInProgress()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var slow = new GatedWrite();
        var write = GatedWrite.Open();

        var first = RunOnceAsync(cache, "same-key", slow, lockDuration: TimeSpan.FromMinutes(10));
        await slow.FirstStarted;
        time.Advance(TimeSpan.FromMinutes(5));
        var second = await RunOnceAsync(cache, "same-key", write);
        slow.Release();
        await first;

        write.Runs.Should().Be(0, "past the default two minutes, a fail-closed caller's longer lock still holds the key");
        ReasonCode(second).Should().Be(McpIdempotency.KeyInProgressReasonCode);
        ((TextContentBlock)second.Content.Single()).Text.Should().Contain("Try again shortly");
    }

    // ---- IdempotencyFilter ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task IdempotencyFilter_RequestOutlivesItsLock_ReleaseLeavesTheNextHoldersLockInPlace()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var cache = NewTenantCache(NewMemoryCache(time));
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        var slow = new GatedWrite();
        var next = new GatedWrite();
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";

        var first = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(slow)).AsTask();
        await slow.FirstStarted;
        time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        var second = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(next)).AsTask();
        await next.FirstStarted;
        var secondsLock = await LockHeldAsync(cache, "idempotency-lock", lockId);

        slow.Release();
        await first;

        secondsLock.Should().NotBeNull();
        (await LockHeldAsync(cache, "idempotency-lock", lockId))
            .Should().Be(secondsLock, "the first request's release must not delete the lock the second request holds now");

        next.Release();
        await second;
        (await LockHeldAsync(cache, "idempotency-lock", lockId)).Should().BeNull("the holder releases its own lock");
    }

    [Fact]
    public async Task IdempotencyFilter_FailOpen_LockFaulted_ReleasesNothing_AndTheHoldersLockStays()
    {
        var inner = NewTenantCache(NewMemoryCache());
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";
        await inner.SetAsync(TenantId, "idempotency-lock", lockId, 1, "another-requests-token");
        var cache = new FaultingTenantCache(inner) { FailReservation = true };
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        var handler = GatedWrite.Open();

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), Handler(handler));

        handler.Runs.Should().Be(1, "fail open: a lock fault still runs the handler");
        cache.Releases.Should().Be(0, "a request that never took the lock has none to release");
        (await LockHeldAsync(inner, "idempotency-lock", lockId)).Should().Be("another-requests-token");
    }

    [Fact]
    public async Task IdempotencyFilter_ClientAbortsWhileTheHandlerRuns_ReleasesItsLock_SoTheRetryIsNotRefusedInProgress()
    {
        // The release used the request's own token: once the client aborted it threw, was caught, and the lock stayed for its whole
        // TTL, so the user's retry was refused 409 for up to two minutes. The handler returns a failure so nothing is cached: the
        // retry's outcome then depends only on the lock.
        var cache = NewTenantCache(NewMemoryCache());
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        var lockId = $"{CallerResolution.ResolveObjectId(Caller().User)}:same-key";
        using var abort = new CancellationTokenSource();
        var abortedRequest = PostWithKey("same-key");
        abortedRequest.RequestAborted = abort.Token;
        var runs = 0;
        EndpointFilterDelegate failing = async _ =>
        {
            Interlocked.Increment(ref runs);
            await abort.CancelAsync();
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        };

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(abortedRequest), failing);

        (await LockHeldAsync(cache, "idempotency-lock", lockId)).Should().BeNull("an aborted request still frees its key");
        var retry = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), failing);
        runs.Should().Be(2, "the retry ran: it was not refused while the aborted request's lock lingered");
        retry.Should().BeAssignableTo<IStatusCodeHttpResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status500InternalServerError, "the handler's own answer, not 409 in progress");
    }

    [Fact]
    public async Task IdempotencyFilter_ClientAbortsAfterTheHandlerSucceeds_StillKeepsTheResponse_SoTheRetryReplaysAndDoesNotRunAgain()
    {
        // The response was kept with the request's own token: once the client aborted, the write threw, was caught, and nothing was
        // kept, so the retry (now free to run, the lock being released) ran the handler a second time: a duplicate write.
        var cache = NewTenantCache(NewMemoryCache());
        var filter = new IdempotencyFilter(cache, NullLogger<IdempotencyFilter>.Instance);
        using var abort = new CancellationTokenSource();
        var abortedRequest = PostWithKey("same-key");
        abortedRequest.RequestAborted = abort.Token;
        var runs = 0;
        EndpointFilterDelegate succeeding = async _ =>
        {
            Interlocked.Increment(ref runs);
            await abort.CancelAsync();
            return Results.Ok(new { sent = true });
        };

        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(abortedRequest), succeeding);
        var retry = PostWithKey("same-key");
        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(retry), succeeding);

        runs.Should().Be(1, "the first request's work was done; the retry replays it instead of doing it again");
        retry.Response.Headers["X-Idempotency-Status"].ToString().Should().Be("cached");
    }

    [Fact]
    public async Task IdempotencyFilter_TwoOverlappingPostsWithOneKey_BothReadTheLockBeforeEitherWrites_RunTheHandlerOnce()
    {
        var gate = new LockReadGate(NewMemoryCache(), key => key.Contains(":idempotency-lock:", StringComparison.Ordinal));
        var filter = new IdempotencyFilter(NewTenantCache(gate), NullLogger<IdempotencyFilter>.Instance);
        var handler = new GatedWrite();
        EndpointFilterDelegate next = async _ =>
        {
            await handler.RunAsync();
            return Results.Ok(new { sent = true });
        };

        var first = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), next).AsTask();
        await gate.FirstArrival;
        var second = filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(PostWithKey("same-key")), next).AsTask();
        gate.Open();
        await handler.FirstStarted;
        handler.Release();
        var results = await Task.WhenAll(first, second);

        handler.Runs.Should().Be(1, "of two requests racing for one key, exactly one may take the lock");
        results.OfType<IStatusCodeHttpResult>().Select(r => r.StatusCode)
            .Should().ContainSingle(code => code == StatusCodes.Status409Conflict);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------------

    private static IDistributedCache NewMemoryCache() =>
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    /// <summary>The in-memory store on a test clock, so a lock's expiry is reached by advancing time, not by waiting.</summary>
    private static IDistributedCache NewMemoryCache(TimeProvider time) =>
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions { Clock = new FakeClock(time) }));

    private static TenantCache NewTenantCache(IDistributedCache inner) => new(inner, NullLogger<TenantCache>.Instance);

    /// <summary>The value the lock entry holds now (the holder's token), or <c>null</c> when nothing holds it.</summary>
    private static Task<string?> LockHeldAsync(ITenantCache cache, string lockResource, string id) =>
        cache.GetAsync<string>(TenantId, lockResource, id, 1);

    private static EndpointFilterDelegate Handler(GatedWrite handler) => async _ =>
    {
        await handler.RunAsync();
        return Results.Ok(new { sent = true });
    };

    private static Task<CallToolResult> RunOnceAsync(
        ITenantCache cache, string key, GatedWrite write, bool failClosed = false, TimeSpan? lockDuration = null)
    {
        var fingerprint = McpIdempotency.FingerprintOf(key, "payload");
        return McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope,
            cache,
            Caller(),
            key,
            fingerprint,
            replay: earlier => new CallToolResult { Content = [new TextContentBlock { Text = $"replayed {earlier.Value}" }] },
            run: async () =>
            {
                await write.RunAsync();
                return (new CallToolResult { Content = [new TextContentBlock { Text = "written" }] }, new RetryEntry(fingerprint, 1));
            },
            NullLogger.Instance,
            CancellationToken.None,
            failClosed,
            lockDuration);
    }

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Oid), new Claim("tid", TenantId)], "Issue3231")),
        TraceIdentifier = "trace-3231",
    };

    private static HttpContext PostWithKey(string key)
    {
        var http = Caller();
        http.Request.Method = HttpMethods.Post;
        http.Request.Headers["X-Idempotency-Key"] = key;
        return http;
    }

    private static string? ReasonCode(CallToolResult result) =>
        result.StructuredContent is { } body && body.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;

    internal sealed record RetryEntry(string Fingerprint, int Value) : IMcpRetryEntry;

    /// <summary>A write that counts its runs and waits until the test releases it, so two calls overlap while it runs.</summary>
    private sealed class GatedWrite
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _runs;

        public static GatedWrite Open()
        {
            var write = new GatedWrite();
            write.Release();
            return write;
        }

        public int Runs => Volatile.Read(ref _runs);

        public Task FirstStarted => _firstStarted.Task;

        public Task BothStarted => _bothStarted.Task;

        public void Release() => _release.TrySetResult();

        public async Task RunAsync()
        {
            var runs = Interlocked.Increment(ref _runs);
            _firstStarted.TrySetResult();
            if (runs == 2)
            {
                _bothStarted.TrySetResult();
            }

            await _release.Task;
        }
    }

    /// <summary>
    /// The race window, made exact: a read of a lock key takes its answer from the store at once (the read has been made), then waits
    /// for <see cref="Open"/> before returning it. Two reads made before the gate opens both answer "no lock", as two requests within one
    /// round trip do. Every other call passes straight through.
    /// </summary>
    private sealed class LockReadGate(IDistributedCache inner, Func<string, bool> isLockKey) : IDistributedCache
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstArrival = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstArrival => _firstArrival.Task;

        public void Open() => _open.TrySetResult();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            var answer = await inner.GetAsync(key, token);
            if (isLockKey(key))
            {
                _firstArrival.TrySetResult();
                await _open.Task;
            }

            return answer;
        }

        public byte[]? Get(string key) => inner.Get(key);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
            inner.SetAsync(key, value, options, token);

        public void Refresh(string key) => inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

        public void Remove(string key) => inner.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);
    }

    /// <summary>A cache store that is down: every call throws, as a Redis outage does.</summary>
    private sealed class ThrowingDistributedCache : IDistributedCache
    {
        private static InvalidOperationException Down() => new("cache unavailable");

        public byte[]? Get(string key) => throw Down();

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Down();

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Down();

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Down();

        public void Refresh(string key) => throw Down();

        public Task RefreshAsync(string key, CancellationToken token = default) => throw Down();

        public void Remove(string key) => throw Down();

        public Task RemoveAsync(string key, CancellationToken token = default) => throw Down();
    }

    /// <summary>An <see cref="Microsoft.Extensions.Internal.ISystemClock"/> over a <see cref="TimeProvider"/>, for the memory cache's expiry.</summary>
    private sealed class FakeClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    /// <summary>
    /// The real cache with one step made to fault: the reservation (the lock) or the set (the remember step). Counts lock releases
    /// (compare-and-delete and plain removes), so a test can show a call released nothing.
    /// </summary>
    private sealed class FaultingTenantCache(ITenantCache inner) : ITenantCache
    {
        private int _releases;

        public bool FailReservation { get; init; }

        public bool FailSet { get; init; }

        public int Releases => Volatile.Read(ref _releases);

        public Task<bool> RemoveIfValueAsync<T>(string tenantId, string resource, string id, int version, T expected, string cacheInstance = "default", CancellationToken ct = default)
        {
            Interlocked.Increment(ref _releases);
            return inner.RemoveIfValueAsync(tenantId, resource, id, version, expected, cacheInstance, ct);
        }

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            FailSet ? throw new InvalidOperationException("cache write failed") : inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            Interlocked.Increment(ref _releases);
            return inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);
        }

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);

        public Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default) =>
            FailReservation ? throw new InvalidOperationException("cache reservation failed") : inner.TrySetIfAbsentAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
    }
}
