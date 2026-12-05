using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Identity;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression.Identity;

/// <summary>
/// REGRESSION GUARD — issue #3732 (owner decision (a)): <see cref="SystemUserIdentityResolver.IsExternalAsync"/> caches ONLY an
/// external (<c>true</c>) answer, in <see cref="ITenantCache"/> under the caller's <c>tid</c> (ADR-009).
/// </summary>
/// <remarks>
/// <para><b>The bug.</b> The resolver cached <c>sprk_isexternal</c>, true OR false, for 10 minutes in raw
/// <see cref="IDistributedCache"/> under <c>identity:sysuser-isexternal:{id}</c> with no tenant segment. The flag is written
/// outside the BFF and nothing evicted the entry, so a user newly flagged external was treated as INTERNAL — shown
/// internal-only messages and un-narrowed documents — for up to 10 minutes.</para>
/// <para><b>WHAT WOULD BREAK IF THIS FILE WERE DELETED:</b> a change that caches the internal answer again (or reads one back,
/// including a stale entry the old code wrote), or drops the tenant from the key, would pass every other test.</para>
/// <para>The resolver is built the way DI builds it (<see cref="ActivatorUtilities"/> over the registered services), with the real
/// <see cref="TenantCache"/> over an in-memory <see cref="IDistributedCache"/>; Dataverse is doubled at the
/// <see cref="IDataverseService"/> boundary (ADR-038), its answer switchable between calls.</para>
/// </remarks>
public sealed class Issue3732_SystemUserIdentityExternalFlagCacheTests
{
    private const string TenantA = "3732aaaa-0000-0000-0000-000000000001";
    private const string TenantB = "3732bbbb-0000-0000-0000-000000000002";
    private static readonly Guid User = Guid.Parse("37320000-0000-0000-0000-00000000cc01");

    [Fact]
    public async Task A_false_answer_is_not_cached_two_checks_read_Dataverse_twice()
    {
        var rig = new Rig { Flag = false, Tenant = TenantA };

        (await rig.IsExternalAsync()).Should().BeFalse();
        (await rig.IsExternalAsync()).Should().BeFalse();

        rig.FlagReads.Should().Be(2, "an internal answer is never served from the cache");
        rig.Keys.Should().BeEmpty("an internal answer is never written");
    }

    [Fact]
    public async Task A_user_flagged_external_between_two_checks_is_external_on_the_second()
    {
        var rig = new Rig { Flag = false, Tenant = TenantA };

        (await rig.IsExternalAsync()).Should().BeFalse();
        rig.Flag = true; // set outside the BFF (e.g. Set-ExternalFlagForB2BGuests.ps1); nothing evicts
        (await rig.IsExternalAsync()).Should().BeTrue("the flag is seen on the very next check, not after a 10-minute TTL");
    }

    [Fact]
    public async Task A_true_answer_is_cached_under_the_tenant_scoped_key()
    {
        var rig = new Rig { Flag = true, Tenant = TenantA };

        (await rig.IsExternalAsync()).Should().BeTrue();
        rig.Flag = false; // un-flagging is the safe direction: still external until the entry expires
        (await rig.IsExternalAsync()).Should().BeTrue();

        rig.FlagReads.Should().Be(1, "an external answer is cached");
        rig.Keys.Should().Equal($"tenant:{TenantA}:sysuser-isexternal:{User:D}:v1");
        rig.TtlOf($"tenant:{TenantA}:sysuser-isexternal:{User:D}:v1").Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task A_stale_false_written_by_the_old_untenanted_key_is_ignored_and_re_read()
    {
        var rig = new Rig { Flag = true, Tenant = TenantA };
        rig.SeedRaw($"identity:sysuser-isexternal:{User:D}", [0]); // what the pre-#3732 code wrote for an internal answer

        (await rig.IsExternalAsync()).Should().BeTrue("a stale internal answer from before the deploy must not survive it");
        rig.FlagReads.Should().Be(1);
    }

    [Fact]
    public async Task A_false_already_in_the_tenant_cache_is_a_miss_and_is_re_read()
    {
        var rig = new Rig { Flag = true, Tenant = TenantA };
        rig.SeedRaw($"tenant:{TenantA}:sysuser-isexternal:{User:D}:v1", Encoding.UTF8.GetBytes("false"));

        (await rig.IsExternalAsync()).Should().BeTrue("only a cached true is a hit");
        rig.FlagReads.Should().Be(1);
    }

    [Fact]
    public async Task Two_tenants_do_not_share_an_entry()
    {
        var rig = new Rig { Flag = true, Tenant = TenantA };
        (await rig.IsExternalAsync()).Should().BeTrue();

        rig.Tenant = TenantB;
        rig.Flag = false;
        (await rig.IsExternalAsync()).Should().BeFalse("tenant B has no entry of its own, so it reads live");

        rig.FlagReads.Should().Be(2);
        rig.Keys.Should().Equal($"tenant:{TenantA}:sysuser-isexternal:{User:D}:v1");
    }

    [Fact]
    public async Task With_no_tenant_nothing_is_read_or_written_and_every_check_reads_live()
    {
        var rig = new Rig { Flag = true, Tenant = null }; // a background caller: no HttpContext

        (await rig.IsExternalAsync()).Should().BeTrue();
        (await rig.IsExternalAsync()).Should().BeTrue();

        rig.FlagReads.Should().Be(2);
        rig.Keys.Should().BeEmpty("no entry is keyed without a tenant (ADR-009) or under a sentinel tenant");
    }

    [Fact]
    public async Task A_request_without_a_tid_claim_is_not_cached()
    {
        var rig = new Rig { Flag = true, Tenant = "", };

        (await rig.IsExternalAsync()).Should().BeTrue();
        (await rig.IsExternalAsync()).Should().BeTrue();

        rig.FlagReads.Should().Be(2);
        rig.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_flag_read_throws_and_caches_nothing()
    {
        var rig = new Rig { Tenant = TenantA, ReadFails = true };

        var act = () => rig.IsExternalAsync();

        await act.Should().ThrowAsync<InvalidOperationException>("a read that fails throws; callers fail closed");
        rig.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_systemuser_row_is_external()
    {
        var rig = new Rig { Tenant = TenantA, RowMissing = true };

        (await rig.IsExternalAsync()).Should().BeTrue("nobody to confirm internal: fail closed");

        // K1: the missing-row answer is external, so it is cached like any external answer (a new request: no memo).
        (await rig.IsExternalAsync()).Should().BeTrue();
        rig.FlagReads.Should().Be(1, "the missing-row answer is external and is served from the tenant cache");
        rig.Keys.Should().Equal($"tenant:{TenantA}:sysuser-isexternal:{User:D}:v1");
    }

    // ---- K2: a faulting tenant cache never fails the check, nor changes the live answer; the caller's cancellation still propagates.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_throwing_tenant_cache_falls_through_to_the_live_answer(bool flag)
    {
        var faulting = FaultingTenantCache(out var gets, out var sets);
        var rig = new Rig(faulting) { Flag = flag, Tenant = TenantA };

        (await rig.IsExternalAsync()).Should().Be(flag, "a cache fault falls through to the live read, which is authoritative");

        rig.FlagReads.Should().Be(1);
        gets().Should().Be(1, "the cache was asked, and threw");
        sets().Should().Be(flag ? 1 : 0, "only an external answer is written, and the write threw");
    }

    [Fact]
    public async Task The_callers_cancellation_still_propagates_through_the_tenant_cache()
    {
        var faulting = FaultingTenantCache(out _, out _);
        var rig = new Rig(faulting) { Flag = false, Tenant = TenantA };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => rig.Resolver.IsExternalAsync(User, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>("a cancellation is not a cache fault to fall through");
        rig.FlagReads.Should().Be(0);
    }

    // ---- K3: the two dependencies the external-flag cache needs are required, so a DI graph without them fails at resolve.

    [Fact]
    public void The_tenant_cache_and_the_http_context_accessor_are_required()
    {
        var dataverse = Mock.Of<IDataverseService>();
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var tenantCache = new TenantCache(cache, NullLogger<TenantCache>.Instance);
        var logger = NullLogger<SystemUserIdentityResolver>.Instance;

        var noTenantCache = () => new SystemUserIdentityResolver(dataverse, cache, logger, null!, Mock.Of<IHttpContextAccessor>());
        var noAccessor = () => new SystemUserIdentityResolver(dataverse, cache, logger, tenantCache, null!);

        noTenantCache.Should().Throw<ArgumentNullException>().WithParameterName("tenantCache");
        noAccessor.Should().Throw<ArgumentNullException>().WithParameterName("httpContextAccessor");
    }

    // ---- K4: one request remembers its own answers, true and false; the next request reads again.

    [Fact]
    public async Task Two_checks_of_the_same_user_in_one_request_make_one_read()
    {
        var rig = new Rig { Flag = false, Tenant = TenantA };
        rig.BeginRequest();

        (await rig.IsExternalAsync()).Should().BeFalse();
        (await rig.IsExternalAsync()).Should().BeFalse();

        rig.FlagReads.Should().Be(1, "the request remembers its own internal answer");
        rig.Keys.Should().BeEmpty("the internal answer is still never written to the shared cache");
    }

    [Fact]
    public async Task Two_requests_make_two_reads_for_an_internal_user_and_see_a_new_flag()
    {
        var rig = new Rig { Flag = false, Tenant = TenantA };

        rig.BeginRequest();
        (await rig.IsExternalAsync()).Should().BeFalse();

        rig.Flag = true; // flagged outside the BFF between the two requests
        rig.BeginRequest();
        (await rig.IsExternalAsync()).Should().BeTrue("the flag takes effect on the next request (owner decision (a))");

        rig.FlagReads.Should().Be(2);
    }

    [Fact]
    public async Task A_read_that_throws_is_not_remembered_and_the_next_check_in_the_request_reads_again()
    {
        var rig = new Rig { Flag = false, Tenant = TenantA, ReadFails = true };
        rig.BeginRequest();

        var act = () => rig.IsExternalAsync();
        await act.Should().ThrowAsync<InvalidOperationException>();

        rig.ReadFails = false;
        (await rig.IsExternalAsync()).Should().BeFalse("the throw was not remembered, so this check read live");
        rig.FlagReads.Should().Be(2);
    }

    [Fact]
    public async Task Different_users_in_one_request_do_not_share_an_entry()
    {
        var other = Guid.Parse("37320000-0000-0000-0000-00000000cc02");
        var rig = new Rig { Flag = false, Tenant = TenantA };
        rig.BeginRequest();

        (await rig.IsExternalAsync(User)).Should().BeFalse();
        rig.Flag = true;
        (await rig.IsExternalAsync(other)).Should().BeTrue("another user's answer is not this user's");
        (await rig.IsExternalAsync(User)).Should().BeFalse("this user's own answer is remembered for the request");

        rig.FlagReads.Should().Be(2, "one read per user");
    }

    /// <summary>An <see cref="ITenantCache"/> whose Get and Set throw a non-cancellation fault (after honouring the caller's token).</summary>
    private static ITenantCache FaultingTenantCache(out Func<int> gets, out Func<int> sets)
    {
        var getCount = 0;
        var setCount = 0;
        var cache = new Mock<ITenantCache>(MockBehavior.Strict);
        cache.Setup(c => c.GetAsync<bool?>(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string _, string _, int _, string _, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref getCount);
                throw new InvalidOperationException("redis down");
            });
        cache.Setup(c => c.SetAsync<bool?>(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<bool?>(),
                It.IsAny<TimeSpan?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string _, string _, int _, bool? _, TimeSpan? _, string _, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref setCount);
                throw new InvalidOperationException("redis down");
            });

        gets = () => Volatile.Read(ref getCount);
        sets = () => Volatile.Read(ref setCount);
        return cache.Object;
    }

    [Fact]
    public async Task An_empty_id_is_external_without_a_read()
    {
        var rig = new Rig { Tenant = TenantA };

        (await rig.Resolver.IsExternalAsync(Guid.Empty)).Should().BeTrue();
        rig.FlagReads.Should().Be(0);
    }

    /// <summary>The resolver over a switchable Dataverse answer, a real TenantCache, and a switchable caller tenant.</summary>
    private sealed class Rig
    {
        private readonly RecordingCache _cache = new();
        private int _flagReads;

        /// <param name="tenantCache">The tenant cache to use instead of the real <see cref="TenantCache"/> (a faulting one, K2).</param>
        public Rig(ITenantCache? tenantCache = null)
        {
            var dataverse = new Mock<IDataverseService>();
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    Interlocked.Increment(ref _flagReads);
                    if (ReadFails)
                        throw new InvalidOperationException("dataverse down");
                    var rows = new EntityCollection();
                    if (RowMissing)
                        return rows;
                    var id = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0];
                    var row = new Entity("systemuser", id);
                    if (Flag is { } flag)
                        row["sprk_isexternal"] = flag;
                    rows.Entities.Add(row);
                    return rows;
                });

            var http = new Mock<IHttpContextAccessor>();
            // Unless a test begins a request, every check is its own request (a fresh HttpContext); null Tenant is no HttpContext.
            http.SetupGet(a => a.HttpContext).Returns(() => _request ?? (Tenant is null ? null : ContextFor(Tenant)));

            var services = new ServiceCollection()
                .AddSingleton(dataverse.Object)
                .AddSingleton<IDistributedCache>(_cache)
                .AddSingleton<ITenantCache>(tenantCache ?? new TenantCache(_cache, NullLogger<TenantCache>.Instance))
                .AddSingleton(http.Object)
                .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
                .BuildServiceProvider();
            Resolver = ActivatorUtilities.CreateInstance<SystemUserIdentityResolver>(services);
        }

        public bool? Flag { get; set; }
        public bool RowMissing { get; init; }
        public bool ReadFails { get; set; }

        private HttpContext? _request;

        /// <summary>Starts a new request for the current <see cref="Tenant"/>: every check until the next call shares its HttpContext.</summary>
        public void BeginRequest() => _request = ContextFor(Tenant ?? "");

        /// <summary>The caller's <c>tid</c>; null is no HttpContext at all, "" is a principal without a <c>tid</c> claim.</summary>
        public string? Tenant { get; set; }

        public SystemUserIdentityResolver Resolver { get; }
        public int FlagReads => _flagReads;
        public IReadOnlyList<string> Keys => _cache.Keys;

        public Task<bool> IsExternalAsync() => Resolver.IsExternalAsync(User);

        public Task<bool> IsExternalAsync(Guid user) => Resolver.IsExternalAsync(user);

        public void SeedRaw(string key, byte[] value) => _cache.Set(key, value, new DistributedCacheEntryOptions());

        public TimeSpan? TtlOf(string key) => _cache.TtlOf(key);

        private static HttpContext ContextFor(string tenant)
        {
            var claims = tenant.Length == 0 ? Array.Empty<Claim>() : new[] { new Claim("tid", tenant) };
            return new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        }
    }

    /// <summary>An in-memory cache that also records the keys written through it (seeded entries excluded) and their TTLs.</summary>
    private sealed class RecordingCache : IDistributedCache
    {
        private readonly MemoryDistributedCache _inner = new(Options.Create(new MemoryDistributedCacheOptions()));
        private readonly List<string> _written = [];
        private readonly Dictionary<string, TimeSpan?> _ttls = [];

        public IReadOnlyList<string> Keys => _written;
        public TimeSpan? TtlOf(string key) => _ttls.TryGetValue(key, out var ttl) ? ttl : null;

        public byte[]? Get(string key) => _inner.Get(key);
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => _inner.GetAsync(key, token);
        public void Refresh(string key) => _inner.Refresh(key);
        public Task RefreshAsync(string key, CancellationToken token = default) => _inner.RefreshAsync(key, token);
        public void Remove(string key) => _inner.Remove(key);
        public Task RemoveAsync(string key, CancellationToken token = default) => _inner.RemoveAsync(key, token);

        // The synchronous Set is how a test seeds what an earlier deploy or request left behind; it is not recorded as written.
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => _inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            _written.Add(key);
            _ttls[key] = options.AbsoluteExpirationRelativeToNow;

            return _inner.SetAsync(key, value, options, token);
        }
    }
}
