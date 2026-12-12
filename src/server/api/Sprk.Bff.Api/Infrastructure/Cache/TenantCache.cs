using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Infrastructure.Cache;

/// <summary>
/// Default <see cref="ITenantCache"/> implementation wrapping <see cref="IDistributedCache"/>
/// (the application's singleton Redis or in-memory provider per <c>CacheModule</c>).
/// </summary>
/// <remarks>
/// Constructs tenant-scoped keys of the form
/// <c>tenant:{tenantId}:{resource}:{id}:v{version}</c>. The configured
/// <c>InstanceName</c> (currently <c>spaarke:</c>) is prepended by
/// <c>StackExchangeRedisCache</c>, not by this wrapper.
/// </remarks>
/// <remarks>
/// Cache metrics (cache.hits / cache.misses / cache.failures / cache.redis_call_duration_ms)
/// are owned by <see cref="Sprk.Bff.Api.Telemetry.CacheMetrics"/> and emitted by
/// <see cref="MetricsDistributedCache"/> at the <see cref="IDistributedCache"/> decorator
/// layer (FR-02 of <c>spaarke-redis-cache-remediation-r2</c>). This wrapper deliberately
/// owns no Meter or instruments.
/// </remarks>
internal sealed class TenantCache : ITenantCache
{
    private const string DefaultCacheInstance = "default";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IDistributedCache _cache;
    private readonly ILogger<TenantCache> _logger;

    /// <summary>
    /// The Redis connection <see cref="TrySetIfAbsentAsync{T}"/> reserves through, or <c>null</c> when the cache is
    /// in-process (Development/Testing in-memory mode, <c>CacheModule</c> branch (b)).
    /// </summary>
    private readonly StackExchange.Redis.IConnectionMultiplexer? _redis;

    /// <summary>The <c>RedisCacheOptions.InstanceName</c> the Redis <see cref="IDistributedCache"/> prefixes keys with.</summary>
    private readonly string? _instanceName;

    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// In-process mode only: makes <see cref="TrySetIfAbsentAsync{T}"/>'s read-then-write one step against every other
    /// reservation in this process — all the atomicity a single-process in-memory cache needs.
    /// </summary>
    private readonly SemaphoreSlim _inProcessReservation = new(1, 1);

    /// <summary>In-process mode (no Redis): <see cref="TrySetIfAbsentAsync{T}"/> is atomic within this process.</summary>
    public TenantCache(IDistributedCache cache, ILogger<TenantCache> logger)
        : this(cache, logger, redis: null, instanceName: null, TimeProvider.System)
    {
    }

    /// <summary>
    /// Redis mode: <paramref name="cache"/> is the <c>StackExchangeRedisCache</c> over <paramref name="redis"/> with
    /// <paramref name="instanceName"/> as its <c>InstanceName</c>, so <see cref="TrySetIfAbsentAsync{T}"/> writes the
    /// key <see cref="GetAsync{T}"/> and <see cref="RemoveAsync"/> use. <c>null</c> <paramref name="redis"/> = in-process mode.
    /// </summary>
    internal TenantCache(
        IDistributedCache cache,
        ILogger<TenantCache> logger,
        StackExchange.Redis.IConnectionMultiplexer? redis,
        string? instanceName,
        TimeProvider timeProvider)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _redis = redis;
        _instanceName = instanceName;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<T?> GetAsync<T>(
        string tenantId,
        string resource,
        string id,
        int version,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var key = BuildKey(tenantId, resource, id, version);
        // Metrics (hits/misses/duration) are emitted by MetricsDistributedCache decorator
        // at the IDistributedCache layer so all cache I/O — including the system-cache
        // exception path — is counted exactly once. R7-S7 sub-gap #2 closure (2026-06-26).
        var bytes = await _cache.GetAsync(key, ct).ConfigureAwait(false);

        if (bytes is null || bytes.Length == 0)
        {
            // FR-03 (task 003): secondary by_resource metric — wrapper layer only, primary
            // cache.misses at decorator layer is unchanged. Resource cardinality bounded (~10-20).
            CacheMetrics.MissesByResourceCounter.Add(
                1,
                new KeyValuePair<string, object?>("resource", resource));
            return default;
        }

        CacheMetrics.HitsByResourceCounter.Add(
            1,
            new KeyValuePair<string, object?>("resource", resource));

        try
        {
            using var stream = new MemoryStream(bytes);
            return await JsonSerializer.DeserializeAsync<T>(stream, SerializerOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(
                ex,
                "TenantCache: failed to deserialize cached value for key '{CacheKey}'. Returning default.",
                key);
            return default;
        }
    }

    public async Task SetAsync<T>(
        string tenantId,
        string resource,
        string id,
        int version,
        T value,
        TimeSpan? ttl = null,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var key = BuildKey(tenantId, resource, id, version);

        using var stream = new MemoryStream();
        await JsonSerializer.SerializeAsync(stream, value, SerializerOptions, ct).ConfigureAwait(false);
        var bytes = stream.ToArray();

        var options = new DistributedCacheEntryOptions();
        if (ttl.HasValue)
        {
            options.AbsoluteExpirationRelativeToNow = ttl.Value;
        }

        // Metrics emitted at IDistributedCache decorator layer (see GetAsync comment).
        await _cache.SetAsync(key, bytes, options, ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(
        string tenantId,
        string resource,
        string id,
        int version,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var key = BuildKey(tenantId, resource, id, version);
        // Metrics emitted at IDistributedCache decorator layer (see GetAsync comment).
        await _cache.RemoveAsync(key, ct).ConfigureAwait(false);
    }

    public async Task<T> GetOrCreateAsync<T>(
        string tenantId,
        string resource,
        string id,
        int version,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var existing = await GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var produced = await factory(ct).ConfigureAwait(false);
        if (produced is not null)
        {
            await SetAsync(tenantId, resource, id, version, produced, ttl, cacheInstance, ct).ConfigureAwait(false);
        }

        return produced!;
    }

    public async Task<string?> GetStringAsync(
        string tenantId,
        string resource,
        string id,
        int version,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var key = BuildKey(tenantId, resource, id, version);
        // Primary cache.hits / cache.misses emitted at IDistributedCache decorator layer.
        // FR-03 (task 003) secondary by_resource metric below.
        var value = await _cache.GetStringAsync(key, ct).ConfigureAwait(false);

        if (string.IsNullOrEmpty(value))
        {
            CacheMetrics.MissesByResourceCounter.Add(
                1,
                new KeyValuePair<string, object?>("resource", resource));
        }
        else
        {
            CacheMetrics.HitsByResourceCounter.Add(
                1,
                new KeyValuePair<string, object?>("resource", resource));
        }

        return value;
    }

    public async Task SetStringAsync(
        string tenantId,
        string resource,
        string id,
        int version,
        string value,
        TimeSpan? ttl = null,
        TimeSpan? slidingExpiration = null,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);
        ArgumentNullException.ThrowIfNull(value);

        var key = BuildKey(tenantId, resource, id, version);
        var options = new DistributedCacheEntryOptions();
        if (ttl.HasValue)
        {
            options.AbsoluteExpirationRelativeToNow = ttl.Value;
        }
        if (slidingExpiration.HasValue)
        {
            options.SlidingExpiration = slidingExpiration.Value;
        }

        // Metrics emitted at IDistributedCache decorator layer (see GetAsync comment).
        await _cache.SetStringAsync(key, value, options, ct).ConfigureAwait(false);
    }

    public async Task RefreshAsync(
        string tenantId,
        string resource,
        string id,
        int version,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var key = BuildKey(tenantId, resource, id, version);
        // Metrics emitted at IDistributedCache decorator layer (see GetAsync comment).
        await _cache.RefreshAsync(key, ct).ConfigureAwait(false);
    }

    public async Task SetSlidingAsync<T>(
        string tenantId,
        string resource,
        string id,
        int version,
        T value,
        TimeSpan slidingExpiration,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);

        var key = BuildKey(tenantId, resource, id, version);

        using var stream = new MemoryStream();
        await JsonSerializer.SerializeAsync(stream, value, SerializerOptions, ct).ConfigureAwait(false);
        var bytes = stream.ToArray();

        var options = new DistributedCacheEntryOptions
        {
            SlidingExpiration = slidingExpiration
        };

        // Metrics emitted at IDistributedCache decorator layer (see GetAsync comment).
        await _cache.SetAsync(key, bytes, options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The field names and "not set" value of <c>Microsoft.Extensions.Caching.StackExchangeRedis</c>'s entry layout:
    /// every <see cref="IDistributedCache"/> entry is a Redis HASH of <c>absexp</c> (absolute expiry, UTC ticks),
    /// <c>sldexp</c> (sliding window, ticks) and <c>data</c> (the bytes), with the key's own TTL set alongside.
    /// <c>Issue3231_TenantCacheSetIfAbsentTests</c> proves the library's own read path reads what is written here.
    /// </summary>
    private const string RedisAbsoluteExpirationField = "absexp";
    private const string RedisSlidingExpirationField = "sldexp";
    private const string RedisDataField = "data";
    private const long RedisNotPresent = -1;

    /// <inheritdoc />
    /// <remarks>
    /// <para><b>Redis mode — design choice (#3231).</b> A plain <c>SET key value PX ttl NX</c> would write a Redis STRING,
    /// but <c>StackExchangeRedisCache</c> keeps every entry as a HASH (see <see cref="RedisDataField"/>), so
    /// <see cref="GetAsync{T}"/> on that key would fail with WRONGTYPE. Instead the entry is written in the library's own
    /// hash layout inside one MULTI/EXEC transaction guarded by a <c>key does not exist</c> condition (WATCH): the
    /// transaction commits only if the key was absent and untouched until EXEC, so of two racing callers exactly one
    /// commits. The result is an ordinary entry under the SAME on-wire key (<see cref="OnWire"/> of
    /// <see cref="BuildKey"/>), readable by <see cref="GetAsync{T}"/> and removable by <see cref="RemoveAsync"/> (a
    /// <c>DEL</c>). A transaction rather than a Lua script: it needs no scripting permission on the managed cache and is
    /// the same mechanism StackExchange.Redis's own <c>LockExtendAsync</c> uses. This write bypasses the
    /// <see cref="IDistributedCache"/> metrics decorator; a fault still surfaces to the caller.</para>
    /// <para><b>In-process mode.</b> A read-then-write of the <see cref="IDistributedCache"/> entry under a process-wide
    /// semaphore: atomic against every other reservation in this process, which is all a single in-memory instance
    /// (Development/Testing) has.</para>
    /// </remarks>
    public async Task<bool> TrySetIfAbsentAsync<T>(
        string tenantId,
        string resource,
        string id,
        int version,
        T value,
        TimeSpan ttl,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        ct.ThrowIfCancellationRequested();

        var key = BuildKey(tenantId, resource, id, version);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);

        if (_redis is not null)
        {
            StackExchange.Redis.RedisKey wireKey = OnWire(_instanceName, key);
            var absoluteExpiry = _timeProvider.GetUtcNow() + ttl;

            var transaction = _redis.GetDatabase().CreateTransaction();
            transaction.AddCondition(StackExchange.Redis.Condition.KeyNotExists(wireKey));
            var write = transaction.HashSetAsync(wireKey,
            [
                new StackExchange.Redis.HashEntry(RedisAbsoluteExpirationField, absoluteExpiry.Ticks),
                new StackExchange.Redis.HashEntry(RedisSlidingExpirationField, RedisNotPresent),
                new StackExchange.Redis.HashEntry(RedisDataField, bytes),
            ]);
            var expire = transaction.KeyExpireAsync(wireKey, ttl);

            if (!await transaction.ExecuteAsync().ConfigureAwait(false))
            {
                // The condition failed: the key was there (or was written by another caller before EXEC).
                return false;
            }

            await write.ConfigureAwait(false);
            await expire.ConfigureAwait(false);
            return true;
        }

        await _inProcessReservation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _cache.GetAsync(key, ct).ConfigureAwait(false);
            if (existing is { Length: > 0 })
            {
                return false;
            }

            await _cache.SetAsync(key, bytes, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, ct)
                .ConfigureAwait(false);
            return true;
        }
        finally
        {
            _inProcessReservation.Release();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para><b>Redis mode (#3231).</b> One MULTI/EXEC transaction guarded by <c>Condition.HashEqual(key, "data", bytes)</c>
    /// (WATCH plus HGET, compared by StackExchange.Redis), then <c>DEL</c>: it commits only if the entry's <see cref="RedisDataField"/>
    /// still holds exactly the bytes <see cref="TrySetIfAbsentAsync{T}"/> writes for <paramref name="expected"/>, and was not changed
    /// before EXEC. Same on-wire key (<see cref="OnWire"/> of <see cref="BuildKey"/>) and same serializer as the reservation. A
    /// transaction rather than a Lua script, for the reason <see cref="TrySetIfAbsentAsync{T}"/> gives.</para>
    /// <para><b>In-process mode.</b> A read, compare and remove under the same semaphore <see cref="TrySetIfAbsentAsync{T}"/> takes,
    /// so no reservation can take the key between this call's read and its remove.</para>
    /// </remarks>
    public async Task<bool> RemoveIfValueAsync<T>(
        string tenantId,
        string resource,
        string id,
        int version,
        T expected,
        string cacheInstance = "default",
        CancellationToken ct = default)
    {
        ValidateArguments(tenantId, resource, id, cacheInstance);
        ct.ThrowIfCancellationRequested();

        var key = BuildKey(tenantId, resource, id, version);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(expected, SerializerOptions);

        if (_redis is not null)
        {
            StackExchange.Redis.RedisKey wireKey = OnWire(_instanceName, key);

            var transaction = _redis.GetDatabase().CreateTransaction();
            transaction.AddCondition(StackExchange.Redis.Condition.HashEqual(wireKey, RedisDataField, bytes));
            var delete = transaction.KeyDeleteAsync(wireKey);

            if (!await transaction.ExecuteAsync().ConfigureAwait(false))
            {
                // The condition failed: the entry is gone, or holds another holder's value.
                return false;
            }

            return await delete.ConfigureAwait(false);
        }

        await _inProcessReservation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = await _cache.GetAsync(key, ct).ConfigureAwait(false);
            if (existing is not { Length: > 0 } || !existing.AsSpan().SequenceEqual(bytes))
            {
                return false;
            }

            await _cache.RemoveAsync(key, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _inProcessReservation.Release();
        }
    }

    /// <summary>
    /// The ONE tenant-scoped key format (before <c>StackExchangeRedisCache</c> prepends the configured
    /// <c>InstanceName</c>). <c>internal</c> so an eviction pattern is built by this same method — with
    /// <see cref="AnyTenant"/> for the tenant and the reader's own id builder for the id — rather than by a
    /// hand-typed string that could drift from what readers write (unified-access-control-r2 task 132).
    /// </summary>
    internal static string BuildKey(string tenantId, string resource, string id, int version)
        => $"tenant:{tenantId}:{resource}:{id}:v{version}";

    /// <summary>
    /// The tenant segment of an eviction pattern: the Redis glob that matches every tenant (task 132). Eviction is
    /// tenant-agnostic because the writer that evicts (a background job, or a request in another tenant) does not
    /// share the tenant the affected user's own requests cached under.
    /// </summary>
    internal const string AnyTenant = "*";

    /// <summary>
    /// The on-wire form of a <see cref="BuildKey"/> key or pattern: the configured <c>InstanceName</c> prepended
    /// exactly as <c>StackExchangeRedisCache</c> prepends it (a raw prefix; null or empty adds nothing).
    /// </summary>
    internal static string OnWire(string? instanceName, string key) => (instanceName ?? string.Empty) + key;

    private static void ValidateArguments(string tenantId, string resource, string id, string cacheInstance)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new ArgumentException("Tenant ID must be a non-empty string.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(resource))
        {
            throw new ArgumentException("Resource must be a non-empty string.", nameof(resource));
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Id must be a non-empty string.", nameof(id));
        }

        if (!string.Equals(cacheInstance, DefaultCacheInstance, StringComparison.Ordinal))
        {
            throw new NotSupportedException(
                $"Cache instance '{cacheInstance}' is not registered. " +
                "Only 'default' is supported today. See NFR-12 for future multi-instance pattern.");
        }
    }
}
