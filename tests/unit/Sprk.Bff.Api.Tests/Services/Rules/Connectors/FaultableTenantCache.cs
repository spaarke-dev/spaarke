using Sprk.Bff.Api.Infrastructure.Cache;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors;

/// <summary>The real cache with faults by key, honouring a cancelled token as a networked one does.</summary>
internal sealed class FaultableTenantCache(ITenantCache inner) : ITenantCache
{
    internal Func<string, bool> FailGet { get; set; } = _ => false;

    internal Func<string, bool> FailSet { get; set; } = _ => false;

    internal Action<string> AfterSet { get; set; } = _ => { };

    public Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return FailGet(id) ? throw new TimeoutException() : inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);
    }

    public async Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null,
        string cacheInstance = "default", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (FailSet(id))
            throw new TimeoutException();
        await inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
        AfterSet(id);
    }

    public Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);

    public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
        inner.GetOrCreateAsync(tenantId, resource, id, version, factory, ttl, cacheInstance, ct);
}
