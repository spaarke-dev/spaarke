// REGRESSION (live) — GitHub #3231: the Redis transactions behind TenantCache.TrySetIfAbsentAsync and TenantCache.RemoveIfValueAsync.
// Issue3231_TenantCacheSetIfAbsentTests proves what is SENT to Redis against a stand-in; only a real server evaluates the condition
// (MULTI/EXEC with KeyNotExists; HashEqual compare-and-delete). This class runs the production TenantCache against a real Redis.

using FluentAssertions;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.Cache;
using StackExchange.Redis;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// Live proof of TenantCache's Redis reservation and release (#3231). Skipped, never failed, unless a Redis is named.
/// <para>RUNBOOK</para>
/// <para>1. Sign in as a user holding a data-access policy assignment on the dev Azure Managed Redis: <c>az login</c>.</para>
/// <para>2. Set <c>SPAARKE_REDIS_ENDPOINT</c> to the cache's host:port, e.g. <c>name.region.redis.azure.net:10000</c> (TLS, Entra token, access keys
/// disabled). For a local redis-server set <c>SPAARKE_REDIS_CONNECTION</c> to its connection string instead (e.g. <c>localhost:6379</c>).</para>
/// <para>3. Run: <c>dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Issue3231_TenantCacheRedisLiveTests"</c>
/// (or <c>--filter "Category=Live"</c>, which also runs other live suites). Without the variables every case reports Skipped.</para>
/// <para>Isolation: every key sits under a fresh <c>live-test-{guid}</c> tenant and the instance prefix <c>spaarke-livetest:</c>, expires within 60 s,
/// and is deleted in <see cref="DisposeAsync"/>. No other key is read or written.</para>
/// <para>Proves: (1) two concurrent reservations of one key, 20 rounds, never both win, and the stored value is the winner's. (2) The reservation
/// carries a TTL. (3) A release with another holder's value deletes nothing. (4) A release with the stored value deletes it and frees the key.
/// (5) The entry is in the library's HASH layout, so the app's own GetAsync reads it and RemoveAsync deletes it.</para>
/// </summary>
[Trait("Category", "Live")]
public sealed class Issue3231_TenantCacheRedisLiveTests : IClassFixture<Issue3231_TenantCacheRedisLiveTests.LiveRedis>, IAsyncLifetime
{
    private const string Resource = "issue3231-live";
    private const int Version = 1;
    private const int Rounds = 20;
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(45);

    private readonly LiveRedis _redis;
    private readonly string _tenantId = $"live-test-{Guid.NewGuid():N}";
    private readonly List<string> _ids = [];

    public Issue3231_TenantCacheRedisLiveTests(LiveRedis redis) => _redis = redis;

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Deletes exactly the keys this test created (the finally of every case, including a failed or skipped one).</summary>
    public async Task DisposeAsync()
    {
        if (_redis.Multiplexer is null || _ids.Count == 0)
        {
            return;
        }

        var database = _redis.Multiplexer.GetDatabase();
        foreach (var id in _ids)
        {
            await database.KeyDeleteAsync(WireKey(id));
        }
    }

    [SkippableFact]
    public async Task TrySetIfAbsent_TwoConcurrentCallsForOneKey_ExactlyOneWins_AndTheStoredValueIsTheWinners()
    {
        Skip.IfNot(_redis.Available, LiveRedis.SkipReason);

        // Two TenantCache instances over one multiplexer: two BFF instances share nothing but Redis, so only Redis can decide the race.
        var first = _redis.NewCache();
        var second = _redis.NewCache();

        for (var round = 0; round < Rounds; round++)
        {
            var id = Track($"race-{round}");
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var a = Task.Run(async () =>
            {
                await start.Task;
                return await first.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, "value-a", Ttl);
            });
            var b = Task.Run(async () =>
            {
                await start.Task;
                return await second.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, "value-b", Ttl);
            });
            start.SetResult();

            var created = await Task.WhenAll(a, b);

            created.Count(won => won).Should().Be(1, $"round {round}: of two concurrent reservations of one key exactly one may create it");
            var winner = created[0] ? "value-a" : "value-b";
            (await first.GetAsync<string>(_tenantId, Resource, id, Version)).Should().Be(winner, $"round {round}: the entry holds the winner's value");
        }
    }

    [SkippableFact]
    public async Task TrySetIfAbsent_OnAbsentKey_SetsATtlNoLongerThanRequested()
    {
        Skip.IfNot(_redis.Available, LiveRedis.SkipReason);
        var cache = _redis.NewCache();
        var id = Track("ttl");

        var created = await cache.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, "held", Ttl);

        created.Should().BeTrue();
        var remaining = await _redis.Multiplexer!.GetDatabase().KeyTimeToLiveAsync(WireKey(id));
        remaining.Should().NotBeNull("a reservation that never expires would hold the key forever");
        remaining!.Value.Should().BeGreaterThan(TimeSpan.Zero).And.BeLessThanOrEqualTo(Ttl);
    }

    [SkippableFact]
    public async Task RemoveIfValue_WithADifferentValue_ReturnsFalse_AndTheKeyIsStillThere()
    {
        Skip.IfNot(_redis.Available, LiveRedis.SkipReason);
        var cache = _redis.NewCache();
        var id = Track("not-the-holder");
        (await cache.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, "token-a", Ttl)).Should().BeTrue();

        var removed = await cache.RemoveIfValueAsync(_tenantId, Resource, id, Version, "token-b");

        removed.Should().BeFalse("token-b does not hold the lock");
        (await _redis.Multiplexer!.GetDatabase().KeyExistsAsync(WireKey(id))).Should().BeTrue();
        (await cache.GetAsync<string>(_tenantId, Resource, id, Version)).Should().Be("token-a");
    }

    [SkippableFact]
    public async Task RemoveIfValue_WithTheStoredValue_ReturnsTrue_TheKeyIsGone_AndItCanBeReserved()
    {
        Skip.IfNot(_redis.Available, LiveRedis.SkipReason);
        var cache = _redis.NewCache();
        var id = Track("holder-releases");
        (await cache.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, "token-a", Ttl)).Should().BeTrue();

        var removed = await cache.RemoveIfValueAsync(_tenantId, Resource, id, Version, "token-a");

        removed.Should().BeTrue();
        (await _redis.Multiplexer!.GetDatabase().KeyExistsAsync(WireKey(id))).Should().BeFalse();
        (await cache.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, "token-b", Ttl))
            .Should().BeTrue("a released key can be taken again");
        (await cache.GetAsync<string>(_tenantId, Resource, id, Version)).Should().Be("token-b");
    }

    [SkippableFact]
    public async Task TrySetIfAbsent_StoredEntry_RoundTripsThroughGetAsync_AndTheLibrarysRemoveDeletesIt()
    {
        Skip.IfNot(_redis.Available, LiveRedis.SkipReason);
        var cache = _redis.NewCache();
        var id = Track("round-trip");
        var payload = new Holder("token-a", 7);

        (await cache.TrySetIfAbsentAsync(_tenantId, Resource, id, Version, payload, Ttl)).Should().BeTrue();

        // A plain SET NX would write a STRING and this read would fail with WRONGTYPE; the HASH layout is what makes it an ordinary entry.
        (await cache.GetAsync<Holder>(_tenantId, Resource, id, Version)).Should().Be(payload);
        await cache.RemoveAsync(_tenantId, Resource, id, Version);
        (await _redis.Multiplexer!.GetDatabase().KeyExistsAsync(WireKey(id))).Should().BeFalse();
    }

    private string Track(string id)
    {
        _ids.Add(id);
        return id;
    }

    private RedisKey WireKey(string id) =>
        TenantCache.OnWire(LiveRedis.InstanceName, TenantCache.BuildKey(_tenantId, Resource, id, Version));

    private sealed record Holder(string Token, int Count);

    /// <summary>
    /// One connection for the class, made only when a Redis is named. Entra path = the way the BFF connects (CacheModule):
    /// TLS, RESP3 and a token credential; here the credential is <see cref="Azure.Identity.DefaultAzureCredential"/> (az login).
    /// A named Redis that cannot be reached FAILS every case rather than skipping them.
    /// </summary>
    public sealed class LiveRedis : IAsyncLifetime
    {
        public const string InstanceName = "spaarke-livetest:";
        public const string SkipReason =
            "No live Redis: set SPAARKE_REDIS_ENDPOINT (host:port of the Azure Managed Redis, Entra auth; sign in with `az login`) " +
            "or SPAARKE_REDIS_CONNECTION (a local redis-server connection string) to run these.";

        private RedisCache? _library;

        public bool Available => Multiplexer is not null;

        public IConnectionMultiplexer? Multiplexer { get; private set; }

        public async Task InitializeAsync()
        {
            var endpoint = Environment.GetEnvironmentVariable("SPAARKE_REDIS_ENDPOINT");
            var connection = Environment.GetEnvironmentVariable("SPAARKE_REDIS_CONNECTION");
            ConfigurationOptions options;
            if (!string.IsNullOrWhiteSpace(endpoint))
            {
                options = ConfigurationOptions.Parse(endpoint);
                options.Ssl = true;
                options.Protocol = RedisProtocol.Resp3;
                await AzureCacheForRedis.ConfigureForAzureWithTokenCredentialAsync(options, new Azure.Identity.DefaultAzureCredential());
            }
            else if (!string.IsNullOrWhiteSpace(connection))
            {
                options = ConfigurationOptions.Parse(connection);
            }
            else
            {
                return;
            }

            options.AbortOnConnectFail = true;
            options.ConnectTimeout = 10000;
            options.SyncTimeout = 10000;
            Multiplexer = await ConnectionMultiplexer.ConnectAsync(options);
            _library = new RedisCache(Options.Create(new RedisCacheOptions
            {
                InstanceName = InstanceName,
                ConnectionMultiplexerFactory = () => Task.FromResult(Multiplexer),
            }));
        }

        public async Task DisposeAsync()
        {
            _library?.Dispose();
            if (Multiplexer is not null)
            {
                await Multiplexer.DisposeAsync();
            }
        }

        /// <summary>The production TenantCache in Redis mode over the real library cache; the real clock, because Redis's TTL is real.</summary>
        public ITenantCache NewCache() =>
            new TenantCache(_library!, NullLogger<TenantCache>.Instance, Multiplexer, InstanceName, TimeProvider.System);
    }
}
