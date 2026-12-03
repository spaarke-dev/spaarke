// REGRESSION — GitHub #3231: ITenantCache had no set-if-absent, so every lock built on it was get-then-set. TenantCache.TrySetIfAbsentAsync
// is atomic in both modes, and what it writes is an ordinary entry:
//   - in-process (Development/Testing in-memory cache): two reservations that overlap cannot both see "absent";
//   - Redis: the entry is written in Microsoft.Extensions.Caching.StackExchangeRedis's own HASH layout (absexp, sldexp, data) inside a
//     transaction conditioned on "key does not exist", under the same InstanceName-prefixed key, so the library's own GetAsync reads it
//     and its RemoveAsync deletes it. A plain SET NX would be a STRING, which the library's read rejects (WRONGTYPE).
// Review of #3231 (lock ownership): TenantCache.RemoveIfValueAsync, the release half, deletes the entry only while it still holds the
// caller's token: in-process under the same semaphore as the reservation; on Redis in a transaction conditioned on HashEqual over the
// same key and the same "data" bytes the reservation wrote.
//
// WHAT RUNS: the production TenantCache over a real MemoryDistributedCache, and over the real RedisCache from
// Microsoft.Extensions.Caching.StackExchangeRedis. The Redis connection is the only stand-in (no Redis server in a test run): a
// database whose hash commands store into a dictionary, so the library's real read path decides whether the written layout works.

using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Infrastructure.Cache;
using StackExchange.Redis;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3231_TenantCacheSetIfAbsentTests
{
    private const string TenantId = "tenant-3231";
    private const string Resource = "issue3231-lock";
    private const string Id = "caller:key";
    private const string InstanceName = "spaarke:";
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
    private static readonly RedisKey WireKey = $"{InstanceName}tenant:{TenantId}:{Resource}:{Id}:v1";

    // ---- in-process mode -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TrySetIfAbsent_InProcess_TwoOverlappingReservations_OnlyOneCreatesTheEntry()
    {
        var store = new HeldReadCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        var cache = new TenantCache(store, NullLogger<TenantCache>.Instance);

        var first = cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "first", Ttl);
        await store.FirstRead;
        var second = cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "second", Ttl);
        store.ReleaseReads();
        var created = await Task.WhenAll(first, second);

        created.Should().Equal(new[] { true, false }, "the second reservation must not read 'absent' while the first is between its read and write");
        (await cache.GetAsync<string>(TenantId, Resource, Id, 1)).Should().Be("first");
    }

    [Fact]
    public async Task TrySetIfAbsent_InProcess_AfterRemove_CanBeTakenAgain_AndAnOrdinarySetCountsAsPresent()
    {
        var cache = new TenantCache(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance);

        (await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "locked", Ttl)).Should().BeTrue();
        await cache.RemoveAsync(TenantId, Resource, Id, 1);
        (await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "locked", Ttl)).Should().BeTrue();
        await cache.SetAsync(TenantId, Resource, "other", 1, "set-by-SetAsync");
        (await cache.TrySetIfAbsentAsync(TenantId, Resource, "other", 1, "locked", Ttl)).Should().BeFalse();
    }

    // ---- Redis mode ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TrySetIfAbsent_Redis_WritesTheLibrarysHashLayout_SoItsGetReadsIt_AndItsRemoveDeletesIt()
    {
        var redis = new FakeRedis();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        using var redisCache = new RedisCache(Options.Create(new RedisCacheOptions
        {
            InstanceName = InstanceName,
            ConnectionMultiplexerFactory = () => Task.FromResult(redis.Multiplexer),
        }));
        var cache = new TenantCache(redisCache, NullLogger<TenantCache>.Instance, redis.Multiplexer, InstanceName, time);

        var created = await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "locked", Ttl);

        created.Should().BeTrue();
        redis.Conditions.Should().ContainSingle().Which.Should().Contain((string)WireKey!).And.Contain("not", "only an absent key may be written");
        redis.Hashes.Should().ContainKey(WireKey);
        ((long)redis.Hashes[WireKey]["absexp"]).Should().Be((time.GetUtcNow() + Ttl).Ticks);
        ((long)redis.Hashes[WireKey]["sldexp"]).Should().Be(-1);
        redis.Expiries[WireKey].Should().Be(Ttl);

        (await cache.GetAsync<string>(TenantId, Resource, Id, 1)).Should().Be("locked", "the library's own read path reads the entry");

        await cache.RemoveAsync(TenantId, Resource, Id, 1);
        redis.Deleted.Should().Contain(WireKey);
    }

    [Fact]
    public async Task TrySetIfAbsent_Redis_KeyAlreadyThere_TransactionDoesNotCommit_ReturnsFalse()
    {
        var redis = new FakeRedis { CommitSucceeds = false };
        using var redisCache = new RedisCache(Options.Create(new RedisCacheOptions
        {
            InstanceName = InstanceName,
            ConnectionMultiplexerFactory = () => Task.FromResult(redis.Multiplexer),
        }));
        var cache = new TenantCache(redisCache, NullLogger<TenantCache>.Instance, redis.Multiplexer, InstanceName, new FakeTimeProvider());

        var created = await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "locked", Ttl);

        created.Should().BeFalse();
        redis.Hashes.Should().BeEmpty();
    }

    // ---- RemoveIfValueAsync: the release half (#3231 review, lock ownership) ---------------------------------------------------------
    // A lock released with an unconditional RemoveAsync can be deleted by a call that does not hold it. RemoveIfValueAsync deletes the
    // entry only while it still holds the caller's token, atomically against TrySetIfAbsentAsync.

    [Fact]
    public async Task RemoveIfValue_InProcess_HeldUnderAnotherToken_IsNotDeleted_OwnTokenIs()
    {
        var cache = new TenantCache(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance);
        (await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "token-a", Ttl)).Should().BeTrue();

        (await cache.RemoveIfValueAsync(TenantId, Resource, Id, 1, "token-b")).Should().BeFalse("token-b does not hold the lock");
        (await cache.GetAsync<string>(TenantId, Resource, Id, 1)).Should().Be("token-a");

        (await cache.RemoveIfValueAsync(TenantId, Resource, Id, 1, "token-a")).Should().BeTrue();
        (await cache.GetAsync<string>(TenantId, Resource, Id, 1)).Should().BeNull();
        (await cache.RemoveIfValueAsync(TenantId, Resource, Id, 1, "token-a")).Should().BeFalse("nothing is left to remove");
    }

    [Fact]
    public async Task RemoveIfValue_InProcess_LockExpiresAndIsRetakenBetweenTheReleasesReadAndDelete_TheNewLockStays()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
        var store = new NextReadGate(new MemoryDistributedCache(
            Options.Create(new MemoryDistributedCacheOptions { Clock = new FakeClock(time) })));
        var cache = new TenantCache(store, NullLogger<TenantCache>.Instance);
        (await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "token-a", Ttl)).Should().BeTrue();

        store.HoldNextRead();
        var release = cache.RemoveIfValueAsync(TenantId, Resource, Id, 1, "token-a");
        await store.Held;
        time.Advance(Ttl + TimeSpan.FromSeconds(1));
        var retake = cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "token-b", Ttl);
        store.Open();
        await release;

        (await retake).Should().BeTrue("token-a's lock had expired");
        (await cache.GetAsync<string>(TenantId, Resource, Id, 1))
            .Should().Be("token-b", "a release that read token-a must not delete the lock token-b took before it deleted");
    }

    [Fact]
    public async Task RemoveIfValue_Redis_ConditionIsHashEqualOnTheKeyAndDataBytesTheReservationWrote_ThenDeletes()
    {
        var redis = new FakeRedis();
        using var redisCache = new RedisCache(Options.Create(new RedisCacheOptions
        {
            InstanceName = InstanceName,
            ConnectionMultiplexerFactory = () => Task.FromResult(redis.Multiplexer),
        }));
        var cache = new TenantCache(redisCache, NullLogger<TenantCache>.Instance, redis.Multiplexer, InstanceName, new FakeTimeProvider());
        (await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "token-a", Ttl)).Should().BeTrue();
        var writtenData = (string)redis.Hashes[WireKey]["data"]!;

        var removed = await cache.RemoveIfValueAsync(TenantId, Resource, Id, 1, "token-a");

        // Known limit: the condition is evaluated by StackExchange.Redis against a real server (WATCH, HGET, compare at EXEC); this
        // stand-in shows only which condition is sent: HashEqual on the same on-wire key, the "data" field and the exact bytes written.
        removed.Should().BeTrue();
        writtenData.Should().Be("\"token-a\"");
        redis.Conditions.Should().HaveCount(2);
        redis.Conditions.Should().ContainSingle(c => c.Contains("data", StringComparison.Ordinal) && c.Contains(writtenData, StringComparison.Ordinal))
            .Which.Should().Contain((string)WireKey!);
        redis.Deleted.Should().Contain(WireKey);
        redis.Hashes.Should().NotContainKey(WireKey);
    }

    [Fact]
    public async Task RemoveIfValue_Redis_ConditionFails_DeletesNothing_ReturnsFalse()
    {
        var redis = new FakeRedis();
        using var redisCache = new RedisCache(Options.Create(new RedisCacheOptions
        {
            InstanceName = InstanceName,
            ConnectionMultiplexerFactory = () => Task.FromResult(redis.Multiplexer),
        }));
        var cache = new TenantCache(redisCache, NullLogger<TenantCache>.Instance, redis.Multiplexer, InstanceName, new FakeTimeProvider());
        (await cache.TrySetIfAbsentAsync(TenantId, Resource, Id, 1, "token-b", Ttl)).Should().BeTrue();
        redis.CommitSucceeds = false;

        var removed = await cache.RemoveIfValueAsync(TenantId, Resource, Id, 1, "token-a");

        removed.Should().BeFalse();
        redis.Deleted.Should().BeEmpty();
        (await cache.GetAsync<string>(TenantId, Resource, Id, 1)).Should().Be("token-b");
    }

    // ---- stand-ins -----------------------------------------------------------------------------------------------------------------

    /// <summary>An <see cref="Microsoft.Extensions.Internal.ISystemClock"/> over a <see cref="TimeProvider"/>, for the memory cache's expiry.</summary>
    private sealed class FakeClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    /// <summary>
    /// Holds ONE read once armed: the read takes its answer from the store at once, then waits for <see cref="Open"/>. Every other read
    /// passes straight through, so a call that is not blocked elsewhere (a reservation with no semaphore) would run to the end meanwhile.
    /// </summary>
    private sealed class NextReadGate(IDistributedCache inner) : IDistributedCache
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        public Task Held => _held.Task;

        public void HoldNextRead() => Volatile.Write(ref _armed, 1);

        public void Open() => _open.TrySetResult();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            var answer = await inner.GetAsync(key, token);
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _held.TrySetResult();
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

    /// <summary>
    /// The in-process race window, made exact: a read takes its answer from the store at once, then waits until the test releases
    /// reads. Without the reservation being one step, two reservations both read "absent" before either writes.
    /// </summary>
    private sealed class HeldReadCache(IDistributedCache inner) : IDistributedCache
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstRead => _firstRead.Task;

        public void ReleaseReads() => _release.TrySetResult();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            var answer = await inner.GetAsync(key, token);
            _firstRead.TrySetResult();
            await _release.Task;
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

    /// <summary>
    /// A Redis connection whose hash, expiry, delete and transaction commands act on dictionaries: enough for RedisCache's read and
    /// remove paths and TenantCache's reservation. A transaction applies its queued writes only when <see cref="CommitSucceeds"/>.
    /// </summary>
    private sealed class FakeRedis
    {
        private readonly Mock<IConnectionMultiplexer> _multiplexer = new();
        private readonly Mock<IDatabase> _database = new();

        public FakeRedis()
        {
            _multiplexer.Setup(m => m.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(_database.Object);
            _multiplexer.Setup(m => m.IsConnected).Returns(true);
            _database.Setup(d => d.Multiplexer).Returns(_multiplexer.Object);

            _database.Setup(d => d.HashGetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue[]>(), It.IsAny<CommandFlags>()))
                .ReturnsAsync((RedisKey key, RedisValue[] fields, CommandFlags _) =>
                    Hashes.TryGetValue(key, out var hash)
                        ? fields.Select(f => hash.TryGetValue(f!, out var v) ? v : RedisValue.Null).ToArray()
                        : fields.Select(_ => RedisValue.Null).ToArray());
            _database.Setup(d => d.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
                .ReturnsAsync((RedisKey key, CommandFlags _) =>
                {
                    Deleted.Add(key);
                    return Hashes.TryRemove(key, out var _);
                });
            _database.Setup(d => d.CreateTransaction(It.IsAny<object>())).Returns(() => NewTransaction());
        }

        public bool CommitSucceeds { get; set; } = true;

        public IConnectionMultiplexer Multiplexer => _multiplexer.Object;

        public ConcurrentDictionary<RedisKey, Dictionary<string, RedisValue>> Hashes { get; } = new();

        public ConcurrentDictionary<RedisKey, TimeSpan?> Expiries { get; } = new();

        public ConcurrentBag<RedisKey> Deleted { get; } = [];

        public ConcurrentBag<string> Conditions { get; } = [];

        private ITransaction NewTransaction()
        {
            var queued = new List<Action>();
            var transaction = new Mock<ITransaction>();
            transaction.Setup(t => t.AddCondition(It.IsAny<Condition>()))
                .Callback((Condition c) => Conditions.Add(c.ToString()!))
                .Returns((ConditionResult)null!);
            transaction.Setup(t => t.HashSetAsync(It.IsAny<RedisKey>(), It.IsAny<HashEntry[]>(), It.IsAny<CommandFlags>()))
                .Callback((RedisKey key, HashEntry[] fields, CommandFlags _) =>
                    queued.Add(() => Hashes[key] = fields.ToDictionary(f => (string)f.Name!, f => f.Value)))
                .Returns(Task.CompletedTask);
            transaction.Setup(t => t.KeyExpireAsync(It.IsAny<RedisKey>(), It.IsAny<TimeSpan?>(), It.IsAny<ExpireWhen>(), It.IsAny<CommandFlags>()))
                .Callback((RedisKey key, TimeSpan? expiry, ExpireWhen _, CommandFlags _) => queued.Add(() => Expiries[key] = expiry))
                .ReturnsAsync(true);
            transaction.Setup(t => t.KeyDeleteAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
                .Callback((RedisKey key, CommandFlags _) => queued.Add(() =>
                {
                    Deleted.Add(key);
                    Hashes.TryRemove(key, out var _);
                }))
                .ReturnsAsync(true);
            transaction.Setup(t => t.ExecuteAsync(It.IsAny<CommandFlags>()))
                .ReturnsAsync(() =>
                {
                    if (CommitSucceeds)
                    {
                        queued.ForEach(apply => apply());
                    }

                    return CommitSucceeds;
                });
            return transaction.Object;
        }
    }
}
