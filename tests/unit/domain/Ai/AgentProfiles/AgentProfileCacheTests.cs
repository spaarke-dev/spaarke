using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles.AgentProfileTestData;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

/// <summary>
/// The per-caller profile cache in <see cref="AgentProfileResolver"/> (specialist-legal-agents-contracts-r2 task 012; needed before
/// the first profile-governed MCP tool, because the MCP host resolves the profile on every request). The real resolver chain runs
/// over the in-memory Dataverse and the in-memory tenant cache; data is synthetic.
///
/// In scope: a second resolve for the same caller reads no rows; one caller's cached rows never serve another caller, another
/// matter or another tenant; the caller is still resolved from the token on every call (a disabled user is refused even with a
/// cached entry); no refusal is cached (no firm layer, a compile refusal, a store failure); a corrupted entry is ignored; a cache that fails
/// does not stop the profile; a principal without a tenant claim does not use the cache; entries expire after the TTL bound.
/// </summary>
public class AgentProfileCacheTests
{
    [Fact]
    public async Task ResolveAsync_SameCallerTwice_SecondCallReadsNoRows()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));

        var first = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        var queriesAfterFirst = rig.Data.Queries;
        var second = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        first.IsResolved.Should().BeTrue();
        second.IsResolved.Should().BeTrue();
        rig.Data.Queries.Should().Be(queriesAfterFirst, "the second resolve uses the cached rows");
        second.Profile!.VersionHash.Should().Be(first.Profile!.VersionHash);
        second.Versions.Should().Equal(first.Versions);
    }

    [Fact]
    public async Task ResolveAsync_TwoCallersInOneTenant_EachGetsOnlyTheirOwnCachedRows()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        rig.AddPerson(CallerBUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Bravo person position.", "person")));

        await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        var b = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerBOid), matterId: null, CancellationToken.None);
        var aAgain = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        b.Profile!.Positions.Select(p => p.Text).Should().Contain("Bravo person position.").And.NotContain("Alpha person position.");
        aAgain.Profile!.Positions.Select(p => p.Text).Should().Contain("Alpha person position.").And.NotContain("Bravo person position.");
    }

    [Fact]
    public async Task ResolveAsync_SameUserInAnotherTenant_DoesNotUseTheFirstTenantsEntry()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();

        await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        var queries = rig.Data.Queries;
        await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid, "41000000-0000-4000-8000-000000000002"), matterId: null, CancellationToken.None);

        rig.Data.Queries.Should().BeGreaterThan(queries, "the cache key is tenant-scoped");
    }

    [Fact]
    public async Task ResolveAsync_MatterAndNoMatter_AreCachedSeparately()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.AddMatter(MatterOne, Layer(ProfileLayerKind.Matter, Position("nda.term", "Matter one position.", "matter")));

        var withMatter = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), MatterOne, CancellationToken.None);
        var noMatter = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        var otherMatter = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), MatterTwo, CancellationToken.None);

        withMatter.Profile!.Positions.Select(p => p.Text).Should().Contain("Matter one position.");
        noMatter.Profile!.Positions.Select(p => p.Text).Should().NotContain("Matter one position.");
        otherMatter.Profile!.Positions.Select(p => p.Text).Should().NotContain("Matter one position.");
    }

    [Fact]
    public async Task ResolveAsync_UserDisabledAfterCaching_IsRefusedEvenWithACachedEntry()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        (await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None)).IsResolved.Should().BeTrue();

        rig.Identity.Users.Remove(CallerAOid.ToString("D"));
        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeFalse();
        result.RefusalCode.Should().Be(AgentProfileResolutionCodes.CallerUnresolved);
    }

    [Fact]
    public async Task ResolveAsync_NoProfileRefusal_IsNotCached()
    {
        var rig = new AgentProfileTestRig();
        var refused = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        rig.AddFirm();
        var resolved = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        refused.RefusalCode.Should().Be(AgentProfileResolutionCodes.NoProfile);
        resolved.IsResolved.Should().BeTrue("a refusal is never cached, so the new firm layer applies on the next call");
    }

    [Fact]
    public async Task ResolveAsync_CompileRefusal_IsNotCached()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var second = rig.AddFirm(); // two active firm rows: the compiler refuses

        var refused = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        rig.Data.Remove(second.ProfileId);
        var resolved = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        refused.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileInvalid);
        resolved.IsResolved.Should().BeTrue("fixing the data applies on the next call");
    }

    [Fact]
    public async Task ResolveAsync_StoreFailure_IsNotCachedAndRecovers()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        rig.Data.Fault = new InvalidOperationException("synthetic store failure");

        var refused = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);
        rig.Data.Fault = null;
        var resolved = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        refused.RefusalCode.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        resolved.IsResolved.Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_CorruptedCacheEntry_IsIgnoredAndTheStoreIsRead()
    {
        var cache = new InMemoryTenantCache();
        var rig = new AgentProfileTestRig { Cache = cache };
        rig.AddFirm();
        var corrupted = new StoredProfileLayers(
            [new StoredProfileLayer(ProfileLayerKind.Firm, Guid.NewGuid(), Guid.NewGuid(), 1, LayerJson: null!)], []);
        await cache.SetAsync(TenantId, AgentProfileResolver.ProfileCacheResource,
            AgentProfileResolver.ProfileCacheId(CallerAUser, null), AgentProfileResolver.ProfileCacheVersion, corrupted);

        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue();
        rig.Data.Queries.Should().BeGreaterThan(0, "the corrupted entry is not trusted");
    }

    [Fact]
    public async Task ResolveAsync_CachedEntryWithAFault_IsIgnored()
    {
        var cache = new InMemoryTenantCache();
        var rig = new AgentProfileTestRig { Cache = cache };
        rig.AddFirm();
        var faulted = new StoredProfileLayers([], ["synthetic-fault"]);
        await cache.SetAsync(TenantId, AgentProfileResolver.ProfileCacheResource,
            AgentProfileResolver.ProfileCacheId(CallerAUser, null), AgentProfileResolver.ProfileCacheVersion, faulted);

        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_CacheThatThrows_StillServesTheProfileFromTheStore()
    {
        var rig = new AgentProfileTestRig { Cache = new ThrowingTenantCache() };
        rig.AddFirm();

        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_CacheTimesOutWithItsOwnCancellation_StillServesTheProfileFromTheStore()
    {
        var rig = new AgentProfileTestRig { Cache = new ThrowingTenantCache(new TaskCanceledException("synthetic cache timeout")) };
        rig.AddFirm();

        var result = await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        result.IsResolved.Should().BeTrue("only the caller's own cancellation propagates; a cache timeout falls back to the store");
    }

    [Fact]
    public async Task ResolveAsync_PrincipalWithoutTenantClaim_DoesNotUseTheCache()
    {
        var cache = new CountingTenantCache();
        var rig = new AgentProfileTestRig { Cache = cache };
        rig.AddFirm();

        await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);

        cache.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ResolveAsync_WritesEntriesWithTheTtlBound()
    {
        var cache = new CountingTenantCache();
        var rig = new AgentProfileTestRig { Cache = cache };
        rig.AddFirm();

        await rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, CancellationToken.None);

        cache.LastTtl.Should().Be(AgentProfileResolver.ProfileCacheTtl);
        AgentProfileResolver.ProfileCacheTtl.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(1)).And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(2));
        cache.LastId.Should().Be(AgentProfileResolver.ProfileCacheId(CallerAUser, null));
    }

    [Fact]
    public async Task ResolveAsync_CancelledToken_Propagates()
    {
        var rig = new AgentProfileTestRig { Cache = new TokenObservingTenantCache() };
        rig.AddFirm();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => rig.Resolver.ResolveAsync(TenantPrincipal(CallerAOid), matterId: null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class ThrowingTenantCache(Exception? failure = null) : ITenantCache
    {
        private readonly Exception _failure = failure ?? new InvalidOperationException("synthetic cache failure");

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            throw _failure;

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            throw _failure;

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            throw _failure;

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            throw _failure;
    }

    /// <summary>A cache that honours the caller's token, as Redis calls do.</summary>
    private sealed class TokenObservingTenantCache : ITenantCache
    {
        private readonly InMemoryTenantCache _inner = new();

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return _inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);
        }

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return _inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
        }

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
            _inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
            _inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);
    }

    private sealed class CountingTenantCache : ITenantCache
    {
        private readonly InMemoryTenantCache _inner = new();

        public int Calls { get; private set; }

        public TimeSpan? LastTtl { get; private set; }

        public string? LastId { get; private set; }

        public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            Calls++;
            return _inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);
        }

        public Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
        {
            Calls++;
            LastTtl = ttl;
            LastId = id;
            return _inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
        }

        public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
        {
            Calls++;
            return _inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);
        }

        public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
        {
            Calls++;
            return _inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);
        }
    }
}
