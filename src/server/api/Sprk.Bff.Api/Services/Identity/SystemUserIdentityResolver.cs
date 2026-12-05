using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Caching;

namespace Sprk.Bff.Api.Services.Identity;

/// <summary>
/// Shared, cached, bidirectional resolver for the Dataverse <c>systemuserid</c> ⇄ Azure AD <c>oid</c>
/// mapping (the <c>systemuser.azureactivedirectoryobjectid</c> cross-reference, ADR-028).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists (CLAUDE.md §11 consolidation point).</b> The <c>oid ⇄ systemuserid</c> lookup is
/// currently re-implemented in ≥5 ad-hoc private copies across the BFF (BriefingService,
/// DocumentCheckoutService, DataverseAccessDataSource, AnalysisEndpoints, UserPrivilegeChecker,
/// RegistrationDataverseService). The notification spine is the first surface that needs BOTH directions
/// from a shared, injectable service: producers hold the outbox <c>OwnerId</c> (a Dataverse
/// <c>systemuserid</c>) and must resolve it to an <c>oid</c> to target a SignalR connection
/// (<see cref="ResolveOidAsync"/>); the poll endpoint holds the caller's JWT <c>oid</c> and must resolve
/// it to a <c>systemuserid</c> to query the outbox (<see cref="ResolveSystemUserIdAsync"/>). This is the
/// third+ independent consumer <c>BriefingService.cs</c> flagged for extraction, so it earns a concrete
/// class + interface. The existing ad-hoc copies are NOT migrated here (high blast radius); see
/// <c>notes/identity-resolver-consolidation-defer.md</c>.
/// </para>
/// <para>
/// The mapping is stable (populated once by the AAD sync), so BOTH id directions (<see cref="ResolveOidAsync"/>,
/// <see cref="ResolveSystemUserIdAsync"/>) are cached in <see cref="IDistributedCache"/> (Redis-first per ADR-009) with a
/// bounded TTL, mirroring <c>BriefingService.ResolveSystemUserIdAsync</c>'s caching approach. Reads/writes fail open — a
/// cache error falls through to a live Dataverse resolve rather than failing the caller.
/// </para>
/// <para>
/// <b>The external flag is cached differently (issue #3732).</b> <see cref="IsExternalAsync"/> caches ONLY a <c>true</c>
/// (external) answer, in <see cref="ITenantCache"/> under the caller's <c>tid</c>; a <c>false</c> (internal) answer is
/// read live every time, so a user flagged external outside the BFF is seen as external on the next check. With no
/// tenant (a background caller, no HttpContext) nothing is cached at all.
/// </para>
/// <para>
/// <b>Disabled systemusers never resolve (issue #1576).</b> A disabled account keeps its oid, so every lookup that
/// maps an oid to a systemuser — here and in any ad-hoc copy — filters <c>isdisabled = false</c>, or carries an
/// explicit <c>includes disabled: &lt;reason&gt;</c> comment where resolving a disabled user is the point (for example a
/// No Access list). Both directions here apply the filter. Known limit: the 10-minute cache below means a newly
/// disabled user can still resolve until the entry expires. Enforced by: <c>SystemUserOidLookupDisabledGuardTests</c>
/// (tests/Spaarke.ArchTests, source scan with a ratchet baseline).
/// </para>
/// </remarks>
public interface ISystemUserIdentityResolver
{
    /// <summary>
    /// Resolves the Azure AD <c>oid</c> for a Dataverse <paramref name="systemUserId"/> via the
    /// <c>systemuser.azureactivedirectoryobjectid</c> column (ADR-028; disabled users excluded). Returns the oid
    /// string ("D" GUID format), or <c>null</c> when the systemuser row is missing, disabled or has no AAD mapping.
    /// </summary>
    Task<string?> ResolveOidAsync(Guid systemUserId, CancellationToken ct = default);

    /// <summary>
    /// Resolves the Dataverse <c>systemuserid</c> for an Azure AD <paramref name="oid"/> by querying the
    /// <c>systemuser</c> entity's <c>azureactivedirectoryobjectid</c> column (ADR-028; disabled users
    /// excluded). Returns the <c>systemuserid</c>, or <c>null</c> when the oid is blank/non-GUID or has no
    /// matching enabled systemuser row.
    /// </summary>
    Task<Guid?> ResolveSystemUserIdAsync(string oid, CancellationToken ct = default);

    /// <summary>
    /// The authoritative internal-vs-external determination for a Dataverse user, read from the
    /// <c>systemuser.sprk_isexternal</c> two-option flag. Returns <c>true</c> when the user is EXTERNAL
    /// (a licensed-but-external systemuser), <c>false</c> when INTERNAL.
    /// <para>
    /// <b>Why a flag, not "is a systemuser".</b> A person we treat as external for internal-only-message
    /// purposes CAN be a licensed <c>systemuser</c> (owner confirmation 2026-07-21). Inferring internal from
    /// record type (systemuser⇒internal) therefore leaks internal-only content to external licensed users.
    /// This is the single authoritative source for the <c>CommunicationAccessContext.IsInternalUser</c> bit
    /// (callers pass <c>IsInternalUser: !await IsExternalAsync(id)</c>) — used by BOTH the notification
    /// fan-out and (via a coordinated messaging-r3 change) the timeline read path.
    /// </para>
    /// <para>
    /// <b>Only <c>true</c> is external</b> (owner round 67, 2026-10-06: "sprk_isexternal means they're external";
    /// the same rule as Restricted sharing, <c>InternalShareEndpoints.ClassifyEligibility</c>). A BLANK flag is
    /// INTERNAL — the column defaults to 'No', and on dev most person users carry no value at all, which
    /// previously excluded them from every internal-only message. External licensed users are marked
    /// <c>true</c> explicitly (B2B guests by <c>scripts/Set-ExternalFlagForB2BGuests.ps1</c>).
    /// </para>
    /// <para>
    /// <b>Still fail-closed where nothing is known:</b> an empty id or a missing systemuser row returns
    /// <c>true</c> (external) — under-deliver, never leak. A read that fails throws (nothing is cached).
    /// </para>
    /// <para>
    /// <b>Only an external answer is cached (issue #3732).</b> <c>sprk_isexternal</c> is written outside the BFF and
    /// nothing evicts this cache, so a cached <c>false</c> would treat a newly flagged external user as internal until it
    /// expired. A <c>true</c> answer is cached for 10 minutes in <see cref="ITenantCache"/> under the caller's
    /// <c>tid</c> (ADR-009); a <c>false</c> answer is never written, and a cached <c>false</c> is read as a miss. With
    /// no tenant, nothing is cached and every call reads live.
    /// </para>
    /// <para>
    /// <b>Per request, both answers are remembered (#3732 review).</b> Within ONE HTTP request a user's answer, true or false,
    /// is kept in that request's <c>HttpContext.Items</c>, so repeated checks make one read; the next request starts empty,
    /// so a newly set flag still takes effect on the next request. A read that throws is never remembered. No HttpContext:
    /// no per-request memo.
    /// </para>
    /// </summary>
    Task<bool> IsExternalAsync(Guid systemUserId, CancellationToken ct = default);
}

/// <summary>
/// Default <see cref="ISystemUserIdentityResolver"/> — see the interface remarks for the Component and
/// Placement justification. Wraps the singleton <see cref="IDataverseService"/> facade (same Dataverse
/// access path the ad-hoc copies use). Caches the two id directions in <see cref="IDistributedCache"/>, and only an
/// external answer of <see cref="IsExternalAsync"/> in <see cref="ITenantCache"/> (issue #3732).
/// </summary>
public sealed class SystemUserIdentityResolver : ISystemUserIdentityResolver
{
    private const string SystemUserEntity = "systemuser";
    private const string AadObjectIdColumn = "azureactivedirectoryobjectid";
    private const string SystemUserIdColumn = "systemuserid";
    private const string IsExternalColumn = "sprk_isexternal";

    private const string SystemUserToOidCacheKeyPrefix = "identity:sysuser-to-oid:";
    private const string OidToSystemUserCacheKeyPrefix = "identity:oid-to-sysuser:";

    /// <summary>
    /// <see cref="ITenantCache"/> resource of a cached EXTERNAL answer: <c>tenant:{tid}:sysuser-isexternal:{systemUserId:D}:v1</c>.
    /// The keys the old code wrote (<c>identity:sysuser-isexternal:{id}</c>, raw and untenanted, true OR false) are never
    /// read again, so a stale internal answer cannot outlive the deploy (issue #3732).
    /// </summary>
    internal const string ExternalityCacheResource = "sysuser-isexternal";

    /// <summary>Schema version of the cached externality value (ADR-009 key versioning).</summary>
    internal const int ExternalityCacheVersion = 1;

    /// <summary>
    /// TTL for the two id directions and for a cached EXTERNAL answer. Mirrors <c>BriefingService.CurrentUserCacheTtl</c>
    /// (10 minutes) so a re-mapped/disabled user surfaces within at most 10 minutes.
    /// </summary>
    /// <remarks>
    /// For the external flag only <c>true</c> is cached (issue #3732), so the 10-minute lag applies only to a user being
    /// UN-flagged: they stay treated as external — internal-only content withheld from them — for up to 10 minutes. That
    /// is the safe direction (under-deliver, never leak). A user newly FLAGGED external is seen on the next check.
    /// </remarks>
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    private readonly IDataverseService _dataverse;
    private readonly IDistributedCache _cache;
    private readonly ITenantCache _tenantCache;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<SystemUserIdentityResolver> _logger;

    /// <param name="dataverse">The Dataverse facade every lookup reads through.</param>
    /// <param name="cache">The cache of the two id directions.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="tenantCache">
    /// The cache of an EXTERNAL answer of <see cref="IsExternalAsync"/> (issue #3732). Required (registered in every
    /// environment by CacheModule), so a DI graph that lacks it fails at resolve instead of silently never caching.
    /// </param>
    /// <param name="httpContextAccessor">
    /// The source of the caller's <c>tid</c>, the tenant segment of the externality key (ADR-009), and of the request whose
    /// <see cref="HttpContext.Items"/> hold the per-request externality memo. Required; no HttpContext (a background caller)
    /// or no <c>tid</c>: nothing is read from or written to the externality cache, and with no HttpContext there is no memo.
    /// </param>
    public SystemUserIdentityResolver(
        IDataverseService dataverse,
        IDistributedCache cache,
        ILogger<SystemUserIdentityResolver> logger,
        ITenantCache tenantCache,
        IHttpContextAccessor httpContextAccessor)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _tenantCache = tenantCache ?? throw new ArgumentNullException(nameof(tenantCache));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
    }

    /// <inheritdoc />
    public async Task<string?> ResolveOidAsync(Guid systemUserId, CancellationToken ct = default)
    {
        if (systemUserId == Guid.Empty)
        {
            return null;
        }

        var cacheKey = SystemUserToOidCacheKeyPrefix + systemUserId.ToString("D");

        // Cache lookup — fail-open on read errors.
        try
        {
            var cached = await _cache.GetAsync(cacheKey, ct).ConfigureAwait(false);
            if (cached is { Length: > 0 })
            {
                return Encoding.UTF8.GetString(cached);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SystemUserIdentityResolver: sysuser→oid cache read failed for {CacheKey}; falling through to live resolve.",
                cacheKey);
        }

        // Live cross-reference: read systemuser.azureactivedirectoryobjectid for this systemuserid (ADR-028).
        var query = new QueryExpression(SystemUserEntity)
        {
            ColumnSet = new ColumnSet(AadObjectIdColumn),
            TopCount = 1,
            NoLock = true
        };
        query.Criteria.AddCondition(SystemUserIdColumn, ConditionOperator.Equal, systemUserId);
        query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);

        var results = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (results.Entities.Count == 0)
        {
            return null;
        }

        // The column is populated by the AAD sync; read defensively (it surfaces as Guid or string).
        var entity = results.Entities[0];
        object? raw = entity.Contains(AadObjectIdColumn) ? entity[AadObjectIdColumn] : null;
        var oid = raw switch
        {
            Guid g when g != Guid.Empty => g.ToString("D"),
            string s when !string.IsNullOrWhiteSpace(s) => s,
            _ => null
        };

        if (string.IsNullOrWhiteSpace(oid))
        {
            // Row exists but has no AAD mapping — return null (delivery becomes a quiet no-op).
            return null;
        }

        await CacheStringAsync(cacheKey, oid, ct).ConfigureAwait(false);
        return oid;
    }

    /// <inheritdoc />
    public async Task<Guid?> ResolveSystemUserIdAsync(string oid, CancellationToken ct = default)
    {
        if (!Guid.TryParse(oid, out var oidGuid) || oidGuid == Guid.Empty)
        {
            _logger.LogDebug(
                "SystemUserIdentityResolver: oid→sysuser called with a blank/non-GUID oid; returning null.");
            return null;
        }

        var cacheKey = OidToSystemUserCacheKeyPrefix + oidGuid.ToString("D");

        // Cache lookup — fail-open on read errors.
        try
        {
            var cached = await _cache.GetAsync(cacheKey, ct).ConfigureAwait(false);
            if (cached is { Length: 16 })
            {
                var cachedGuid = new Guid(cached);
                if (cachedGuid != Guid.Empty)
                {
                    return cachedGuid;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SystemUserIdentityResolver: oid→sysuser cache read failed for {CacheKey}; falling through to live resolve.",
                cacheKey);
        }

        // Live cross-reference via systemuser.azureactivedirectoryobjectid (ADR-028), disabled users excluded.
        var query = new QueryExpression(SystemUserEntity)
        {
            ColumnSet = new ColumnSet(SystemUserIdColumn),
            TopCount = 1,
            NoLock = true
        };
        query.Criteria.AddCondition(AadObjectIdColumn, ConditionOperator.Equal, oidGuid);
        query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);

        var results = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (results.Entities.Count == 0)
        {
            return null;
        }

        var systemUserId = results.Entities[0].Id;
        if (systemUserId == Guid.Empty)
        {
            return null;
        }

        // Cache write — fail-open on write errors.
        try
        {
            await _cache.SetAsync(
                cacheKey,
                systemUserId.ToByteArray(),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheTtl },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SystemUserIdentityResolver: oid→sysuser cache write failed for {CacheKey}; next call will re-resolve.",
                cacheKey);
        }

        return systemUserId;
    }

    /// <inheritdoc />
    public async Task<bool> IsExternalAsync(Guid systemUserId, CancellationToken ct = default)
    {
        // Fail-closed: an unresolved user is treated as external for internal-only exclusion.
        if (systemUserId == Guid.Empty)
        {
            return true;
        }

        var request = _httpContextAccessor.HttpContext;

        // This request's own answers first (#3732 review K4): a second check of the same user in the same request makes no
        // second read. Holds true AND false, for this request only — see ExternalityReads for why a per-request false is safe.
        var memo = ExternalityReads.StoreOf(request);
        if (memo is not null && memo.TryGetValue(systemUserId, out var known))
        {
            return known;
        }

        // The caller's tid (ADR-009 tenant segment), or null — then nothing is read from or written to the cache (issue #3732).
        var tenantId = CachedAccessDataSource.TenantFor(request?.User);
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            tenantId = null;
        }

        var cacheId = systemUserId.ToString("D");

        // Cache lookup — ONLY a cached `true` is a hit. A cached `false` (or any other value) is a miss and is re-read, so
        // an internal answer can never be served from the cache (issue #3732). Fail-open on read errors (a cache error
        // falls through to the live read, which is authoritative).
        if (tenantId is not null)
        {
            try
            {
                var cached = await _tenantCache.GetAsync<bool?>(
                    tenantId, ExternalityCacheResource, cacheId, ExternalityCacheVersion, ct: ct).ConfigureAwait(false);
                if (cached == true)
                {
                    memo?.TryAdd(systemUserId, true);
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "SystemUserIdentityResolver: isexternal cache read failed for {SystemUserId}; falling through to live resolve.",
                    cacheId);
            }
        }

        // Live read of systemuser.sprk_isexternal (two-option, column default 'No'/internal).
        var query = new QueryExpression(SystemUserEntity)
        {
            ColumnSet = new ColumnSet(IsExternalColumn),
            TopCount = 1,
            NoLock = true
        };
        query.Criteria.AddCondition(SystemUserIdColumn, ConditionOperator.Equal, systemUserId);

        var results = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);

        // A missing row → external (fail closed: nobody to confirm). On a row, ONLY a stored `true` is external:
        // a blank flag is internal (owner round 67 — the column defaults to 'No', and blank must mean the same
        // thing here as it does for Restricted sharing).
        bool isExternal;
        if (results.Entities.Count == 0)
        {
            _logger.LogWarning(
                "SystemUserIdentityResolver: systemuser {SystemUserId} not found reading '{Column}' — treating as EXTERNAL (fail closed).",
                systemUserId, IsExternalColumn);
            isExternal = true;
        }
        else
        {
            isExternal = results.Entities[0].GetAttributeValue<bool?>(IsExternalColumn) == true;
        }

        // Cache write — ONLY an external answer, and only under a tenant (issue #3732). An internal answer is never written:
        // the flag is set outside the BFF and nothing evicts this cache, so a cached `false` would hide a newly flagged user.
        // Fail-open on write errors.
        if (isExternal && tenantId is not null)
        {
            try
            {
                await _tenantCache.SetAsync<bool?>(
                    tenantId, ExternalityCacheResource, cacheId, ExternalityCacheVersion, true, CacheTtl, ct: ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "SystemUserIdentityResolver: isexternal cache write failed for {SystemUserId}; next call will re-resolve.",
                    cacheId);
            }
        }

        // Only an answer that was actually determined reaches here (a live read, or the missing-row rule); a read that threw
        // never does, so a throw is never remembered and the next check in the same request reads again.
        memo?.TryAdd(systemUserId, isExternal);
        return isExternal;
    }

    /// <summary>
    /// #3732 review K4: ONE request's externality answers, keyed by <c>systemuserid</c>, in that request's
    /// <see cref="HttpContext.Items"/> (the shape of <c>PlaybookAuthorizationFilter.PlaybookUseReads</c>, #3731), so a request
    /// that checks the same user more than once (a fan-out, a list narrowed per row, a filter then its handler) reads
    /// <c>sprk_isexternal</c> once.
    /// </summary>
    /// <remarks>
    /// <para><b>What is kept.</b> True AND false, but only an answer that was determined: a successful live read, a tenant-cache
    /// hit, or the missing-row rule (external). A read that throws is never kept, so the next check in the same request reads
    /// again. Keyed by user id, so two users never share an entry.</para>
    /// <para><b>Why a per-request <c>false</c> is safe (owner decision (a) on #3732).</b> The decision is that a user flagged
    /// external outside the BFF must be seen as external on the NEXT request, which is why no <c>false</c> is ever written to
    /// the shared <see cref="ITenantCache"/>. This store dies with its request: the next request starts empty and reads live, so
    /// a newly set flag still takes effect on the next request. Within one request, every check agreeing on one answer is the
    /// same consistency a single read at the start of the request would give.</para>
    /// <para><b>For how long.</b> The store lives and dies with the request: nothing is shared across requests and there is no
    /// process-wide state here (the static members hold no answers). No HttpContext (a background caller), or one that has
    /// ended: no memo, every check reads as before.</para>
    /// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>CallerWhoAmIMemo</c> and
    /// <c>PlaybookUseReads</c> (other per-request answers, other keys) and <see cref="ITenantCache"/> (cross-request; must
    /// not hold a <c>false</c>). Extension: neither memo holds an externality answer, and the tenant cache cannot hold the
    /// internal one. Cost of doing nothing: every repeated check of one user in one request is another Dataverse read.</para>
    /// </remarks>
    private static class ExternalityReads
    {
        /// <summary>The <see cref="HttpContext.Items"/> key; a private object, so no other code can reach it.</summary>
        private static readonly object ItemsKey = new();

        /// <summary>
        /// The store of <paramref name="request"/>, created on first use; <see langword="null"/> without a request or once it
        /// has ended. Locks the request, then its <c>Items</c>, in the order <c>CallerWhoAmIMemo</c> does (#2851).
        /// </summary>
        internal static ConcurrentDictionary<Guid, bool>? StoreOf(HttpContext? request)
        {
            if (request is null)
            {
                return null;
            }

            try
            {
                lock (request)
                {
                    var items = request.Items;
                    lock (items)
                    {
                        if (items.TryGetValue(ItemsKey, out var held) && held is ConcurrentDictionary<Guid, bool> store)
                        {
                            return store;
                        }

                        var created = new ConcurrentDictionary<Guid, bool>();
                        items[ItemsKey] = created;
                        return created;
                    }
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or NullReferenceException)
            {
                return null; // an ended request: no memo, every check reads as before
            }
        }
    }

    private async Task CacheStringAsync(string cacheKey, string value, CancellationToken ct)
    {
        try
        {
            await _cache.SetAsync(
                cacheKey,
                Encoding.UTF8.GetBytes(value),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheTtl },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "SystemUserIdentityResolver: sysuser→oid cache write failed for {CacheKey}; next call will re-resolve.",
                cacheKey);
        }
    }
}
