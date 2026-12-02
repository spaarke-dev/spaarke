// REGRESSION — GitHub #3231: the idempotency in-flight lock was get-then-set. McpIdempotency.TryLockAsync (the MCP tools' retry key)
// and IdempotencyFilter.TryAcquireLockAsync (X-Idempotency-Key routes) read the lock key and then wrote it, so two requests with one
// key that arrived within one round trip both saw "no lock" and both ran the write (two sprk_analysis rows; a handler run twice).
// Fixed by ITenantCache.TrySetIfAbsentAsync (atomic), used by both. Also covers McpIdempotency's fail-closed mode (D-040-1): a cache
// fault before the write refuses the call and nothing runs; the default stays fail-open.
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
using ModelContextProtocol.Protocol;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp;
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

    // ---- IdempotencyFilter ---------------------------------------------------------------------------------------------------------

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

    private static TenantCache NewTenantCache(IDistributedCache inner) => new(inner, NullLogger<TenantCache>.Instance);

    private static Task<CallToolResult> RunOnceAsync(ITenantCache cache, string key, GatedWrite write, bool failClosed = false)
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
            failClosed);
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

    /// <summary>The real cache with one step made to fault: the reservation (the lock) or the set (the remember step).</summary>
    private sealed class FaultingTenantCache(ITenantCache inner) : ITenantCache
    {
        public bool FailReservation { get; init; }

        public bool FailSet { get; init; }

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            FailSet ? throw new InvalidOperationException("cache write failed") : inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);

        public Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default) =>
            FailReservation ? throw new InvalidOperationException("cache reservation failed") : inner.TrySetIfAbsentAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
    }
}
