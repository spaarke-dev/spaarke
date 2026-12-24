using System.Security.Claims;
using System.Text.Json;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// Agent profile resolver (specialist-legal-agents-contracts-r2 task 011 · FR-09, FR-16, NFR-01; ADR-028, ADR-039).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: ICallerSystemUserResolver (token → systemuserid, fails honestly), AgentProfileCompiler (layers → one profile, task 003)
//     and AgentProfileStore (rows → layers, this task). Nothing joins them: no code path answers "what is THIS caller's profile".
//   Extension: it is the join, not a second identity or compile mechanism: it calls the three above in order and adds only the fail-closed
//     mapping (CALLER_UNRESOLVED, NO_PROFILE, PROFILE_INVALID, PROFILE_UNAVAILABLE). It implements the PublicContracts
//     IAgentProfileToolAccess so the MCP host can name a PublicContracts type only (ADR-013), the DetachedPlaybookRunner precedent.
//   Cost of doing nothing: a run or a tool list would have to pick a profile without a caller, so the agent could serve another
//     attorney's profile or a default, which FR-09 forbids.
// =============================================================================

/// <summary>The version of one layer that went into a resolved profile (what a run record names, task 012).</summary>
/// <param name="Layer">The layer.</param>
/// <param name="ProfileId">The <c>sprk_agentprofile</c> row.</param>
/// <param name="VersionId">The <c>sprk_agentprofileversion</c> row compiled.</param>
/// <param name="VersionNumber">The version number within the profile (0 when the row states none).</param>
public sealed record AgentProfileLayerVersion(ProfileLayerKind Layer, Guid ProfileId, Guid VersionId, int VersionNumber);

/// <summary>
/// The outcome of resolving the signed-in caller's profile: either <see cref="Profile"/> or a refusal, never both and never a default.
/// </summary>
public sealed record AgentProfileResolution
{
    /// <summary>The caller's compiled profile; null when refused.</summary>
    public CompiledAgentProfile? Profile { get; init; }

    /// <summary>The layer versions that were compiled, in compile order. Empty when refused.</summary>
    public IReadOnlyList<AgentProfileLayerVersion> Versions { get; init; } = [];

    /// <summary>
    /// The parsed layer bodies that were compiled, in compile order and index-aligned with <see cref="Versions"/> (task 030: the profile page
    /// shows each layer and diffs it against the firm's). Empty when refused.
    /// </summary>
    public IReadOnlyList<ProfileLayer> Layers { get; init; } = [];

    /// <summary>One of <see cref="AgentProfileResolutionCodes"/>; null when resolved.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>An identifier-only explanation of a refusal (a reason id or row ids, never content); null when resolved.</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// The Dataverse <c>systemuserid</c> the profile was resolved for (the token's user, task 020: a review run records its starter);
    /// null when refused.
    /// </summary>
    public Guid? SystemUserId { get; init; }

    /// <summary>True when a profile was resolved.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Profile))]
    public bool IsResolved => Profile is not null;

    internal static AgentProfileResolution Refused(string code, string detail) =>
        new() { RefusalCode = code, Detail = detail };
}

/// <summary>
/// Resolves the signed-in caller's compiled agent profile (FR-09): the caller is the token's user (never an agent id, argument or
/// header), the layers are that caller's own, and anything short of a compiled profile is a refusal.
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> <see cref="AgentProfileResolutionCodes.CallerUnresolved"/> when the token maps to no active Dataverse user;
/// <see cref="AgentProfileResolutionCodes.CallerExternal"/> when that user is flagged <c>sprk_isexternal</c> (uac-r2 F1: the one externality
/// definition, <see cref="CallerExternality.ClassifyCallerAsync"/>; a lookup fault is <see cref="AgentProfileResolutionCodes.ProfileUnavailable"/>);
/// <see cref="AgentProfileResolutionCodes.NoProfile"/> when no firm layer is in force (a Person or Matter layer alone is not a
/// profile, and a caller with only the firm layer gets the firm's profile: the firm baseline is every caller's);
/// <see cref="AgentProfileResolutionCodes.ProfileInvalid"/> when data exists that cannot be used (a body that does not parse, a body whose
/// <c>layer</c> is not the row's, an unusable row, a layer set the compiler refuses);
/// <see cref="AgentProfileResolutionCodes.ProfileUnavailable"/> when the store cannot be read. None falls back to a default and none
/// reads another caller's rows.</para>
/// <para><b>Layer authority.</b> A layer's kind is the row's <c>sprk_layer</c>. A body that states a different <c>layer</c> is refused, so a
/// Person row cannot present itself as the firm's.</para>
/// <para><b>Profile cache</b> (the MCP host resolves the profile on every request, McpModule.ConfigureSessionOptions in stateless
/// mode). The caller's layer <b>rows</b> are cached, not the decision (ADR-009: data only), in the tenant cache for
/// <see cref="ProfileCacheTtl"/>, keyed by the token's tenant and the resolved <c>systemuserid</c> plus the matter. Every call
/// still resolves the caller from the token first, then parses and compiles, so a cached entry can only ever be the caller's own
/// rows and every refusal rule still runs. Only rows that resolved to a profile are cached: every refusal (a store failure, a faulted
/// read, no firm layer, a body that does not parse, a compile refusal) is never cached, so fixing the data takes effect on the next
/// call. A profile change or rollback is in force within <see cref="ProfileCacheTtl"/>. A principal without a tenant claim, or a cache
/// that fails, reads the store
/// directly. The profile write path (task 030) moves the author's <b>write generation</b> (<see cref="ProfileGenerationResource"/>), which is part of every cache key the
/// resolver reads and writes for that user, so a write makes every cached entry of the author (no matter and every matter) unreadable at once; entries of other
/// attorneys (a matter layer they share) expire within <see cref="ProfileCacheTtl"/>. A generation that cannot be read means no cache for that call.</para>
/// <para>Scoped, because <see cref="ICallerSystemUserResolver"/> is.</para>
/// </remarks>
public sealed class AgentProfileResolver : IAgentProfileToolAccess
{
    /// <summary>Tenant-cache resource for a caller's profile layer rows (on-wire <c>spaarke:tenant:{tid}:agent-profile-layers:{id}:v1</c>).</summary>
    internal const string ProfileCacheResource = "agent-profile-layers";

    /// <summary>Schema version of the cached <see cref="StoredProfileLayers"/> payload.</summary>
    internal const int ProfileCacheVersion = 1;

    /// <summary>How long a caller's rows are reused: the owner's 1–2 minute bound (project CLAUDE.md §2; ADR-009 short TTL).</summary>
    internal static readonly TimeSpan ProfileCacheTtl = TimeSpan.FromSeconds(90);

    /// <summary>Tenant-cache resource for a caller's write generation: an opaque token the profile writer replaces on every write.</summary>
    internal const string ProfileGenerationResource = "agent-profile-generation";

    /// <summary>How long a generation token lives: well past <see cref="ProfileCacheTtl"/>, so an entry cached before a write has expired by the time its token does.</summary>
    internal static readonly TimeSpan ProfileGenerationTtl = TimeSpan.FromMinutes(5);

    private readonly ICallerSystemUserResolver _callers;
    private readonly ISystemUserIdentityResolver _identities;
    private readonly AgentProfileStore _store;
    private readonly AgentProfileCompiler _compiler;
    private readonly ITenantCache _cache;
    private readonly ILogger<AgentProfileResolver> _logger;

    public AgentProfileResolver(
        ICallerSystemUserResolver callers,
        ISystemUserIdentityResolver identities,
        AgentProfileStore store,
        AgentProfileCompiler compiler,
        ITenantCache cache,
        ILogger<AgentProfileResolver> logger)
    {
        _callers = callers ?? throw new ArgumentNullException(nameof(callers));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The cache id of a caller's rows: the subject (<c>systemuserid</c>) and the matter, or <c>none</c>.</summary>
    internal static string ProfileCacheId(Guid systemUserId, Guid? matterId) =>
        $"{systemUserId:D}:{(matterId is { } matter ? matter.ToString("D") : "none")}";

    /// <summary>
    /// Resolves <paramref name="caller"/>'s profile: the firm layer, the caller's own person layer and, when
    /// <paramref name="matterId"/> is given, that matter's layer. Never throws for a data or identity problem; only the caller's own
    /// cancellation propagates.
    /// </summary>
    /// <param name="caller">The signed-in principal of the request.</param>
    /// <param name="matterId">The matter the run is about, or null. The caller must already be known to be allowed to read it (FR-11);
    /// the resolver does not check matter access.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task<AgentProfileResolution> ResolveAsync(ClaimsPrincipal? caller, Guid? matterId, CancellationToken ct) =>
        ResolveCallerAsync(caller, matterId, useCache: true, ct);

    /// <summary>
    /// <see cref="ResolveAsync"/> that never reads or writes the layer-row cache (task 030: the profile page and the write path read what
    /// is stored now, not what was cached up to <see cref="ProfileCacheTtl"/> ago). The same refusals; the caller still comes from the token.
    /// </summary>
    internal Task<AgentProfileResolution> ResolveUncachedAsync(ClaimsPrincipal? caller, Guid? matterId, CancellationToken ct) =>
        ResolveCallerAsync(caller, matterId, useCache: false, ct);

    private async Task<AgentProfileResolution> ResolveCallerAsync(ClaimsPrincipal? caller, Guid? matterId, bool useCache, CancellationToken ct)
    {
        // ---- 1. Who. The only input that selects a profile is the token's user, and only an internal user has one (uac-r2 F1). ----
        var who = await ClassifyProfileCallerAsync(caller, _callers, _identities, _logger, ct).ConfigureAwait(false);
        if (who.RefusalCode is not null)
        {
            return Refuse(who.RefusalCode, who.Detail!);
        }

        var systemUserId = who.SystemUserId;

        if (matterId == Guid.Empty)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, "matter-id-empty");
        }

        return await ResolveForSubjectAsync(systemUserId, matterId, useCache ? TenantResolution.ResolveTenantId(caller) : null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The caller step of every principal-driven profile path (this resolver and <see cref="AgentProfileWriter"/>; uac-r2 F1): the one externality
    /// definition, <see cref="CallerExternality.ClassifyCallerAsync"/>, reduced as <c>RulesFieldOutcomesEndpoints.IsInternalCaller</c> reduces it
    /// (internal = not external and a non-empty <c>systemuserid</c>). No active systemuser is <see cref="AgentProfileResolutionCodes.CallerUnresolved"/>;
    /// a flagged <c>sprk_isexternal</c> caller (only a stored <c>true</c>) is <see cref="AgentProfileResolutionCodes.CallerExternal"/>; a fault of either
    /// lookup is <see cref="AgentProfileResolutionCodes.ProfileUnavailable"/>, never an admission. Only the caller's own cancellation propagates.
    /// </summary>
    /// <returns>The internal caller's <c>systemuserid</c> with no refusal, or a refusal code and an identifier-only detail.</returns>
    internal static async Task<(Guid SystemUserId, string? RefusalCode, string? Detail)> ClassifyProfileCallerAsync(
        ClaimsPrincipal? caller, ICallerSystemUserResolver callers, ISystemUserIdentityResolver identities, ILogger logger, CancellationToken ct)
    {
        CallerExternalityVerdict verdict;
        try
        {
            verdict = await CallerExternality.ClassifyCallerAsync(caller, callers, identities, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // "Could not tell" is never "internal". Type only; the message may name a query.
            logger.LogWarning(
                "AgentProfiles: the caller's externality could not be read ({ExceptionType}); the caller gets no profile.", ex.GetType().Name);
            return (Guid.Empty, AgentProfileResolutionCodes.ProfileUnavailable, "caller-externality-unverified");
        }

        var systemUserId = verdict.SystemUserId ?? Guid.Empty;
        if (!verdict.IsExternal && systemUserId != Guid.Empty)
        {
            return (systemUserId, null, null);
        }

        return systemUserId == Guid.Empty
            ? (Guid.Empty, AgentProfileResolutionCodes.CallerUnresolved, "no-systemuser")
            : (Guid.Empty, AgentProfileResolutionCodes.CallerExternal, "caller-external");
    }

    /// <summary>
    /// Resolves the profile of the Dataverse user <paramref name="systemUserId"/> with no caller principal, for a background step that must
    /// compile the profile a run's starter had (specialist-legal-agents-contracts-r2 task 020: a review's completion re-reads the starter's
    /// own layers and checks the compiled hash against the one the run recorded at start). No tenant claim means the rows are read from the
    /// store, never from the cache, so a profile changed since the start is seen as changed. The same refusals as <see cref="ResolveAsync"/>;
    /// the matter layer is never included.
    /// </summary>
    internal Task<AgentProfileResolution> ResolveForSystemUserAsync(Guid systemUserId, CancellationToken ct) =>
        systemUserId == Guid.Empty
            ? Task.FromResult(Refuse(AgentProfileResolutionCodes.CallerUnresolved, "no-systemuser"))
            : ResolveForSubjectAsync(systemUserId, matterId: null, tenantId: null, ct);

    private async Task<AgentProfileResolution> ResolveForSubjectAsync(Guid systemUserId, Guid? matterId, string? tenantId, CancellationToken ct)
    {
        // ---- 2. The caller's rows. ------------------------------------------------------------------------------------------
        var cacheId = ProfileCacheId(systemUserId, matterId);
        if (tenantId is not null)
        {
            // The caller's write generation (task 030, K2): a profile write moves it, so entries cached before the write (any matter) are never read again.
            var generation = await ReadGenerationAsync(tenantId, systemUserId, ct).ConfigureAwait(false);
            if (generation is null)
            {
                tenantId = null; // the generation cannot be known: read the store and cache nothing
            }
            else
            {
                cacheId += generation;
            }
        }

        StoredProfileLayers stored;
        bool fromCache;
        try
        {
            (stored, fromCache) = await ReadLayersAsync(tenantId, cacheId, systemUserId, matterId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Only the caller's own cancellation propagates; any other cancellation (a store timeout) is a store failure below.
            throw;
        }
        catch (Exception ex)
        {
            // Nothing is known about what the profile says: refuse, never assume a default. Type only; the message may name a query.
            _logger.LogWarning(
                "AgentProfileResolver: the profile store could not be read ({ExceptionType}); the caller gets no profile.",
                ex.GetType().Name);
            return Refuse(AgentProfileResolutionCodes.ProfileUnavailable, "store-read-failed");
        }

        if (stored.Faults.Count > 0)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, string.Join(";", stored.Faults));
        }

        if (!stored.Layers.Any(l => l.Kind == ProfileLayerKind.Firm))
        {
            return Refuse(AgentProfileResolutionCodes.NoProfile, "no-firm-layer");
        }

        // ---- 3. Bodies. A layer is what its row says it is. ---------------------------------------------------------------
        var layers = new List<ProfileLayer>(stored.Layers.Count);
        foreach (var stage in stored.Layers)
        {
            var layer = TryParse(stage.LayerJson);
            if (layer is null)
            {
                return Refuse(AgentProfileResolutionCodes.ProfileInvalid, $"layer-body-invalid:{stage.ProfileId}");
            }

            if (layer.Kind != stage.Kind)
            {
                return Refuse(AgentProfileResolutionCodes.ProfileInvalid, $"layer-body-not-the-rows-layer:{stage.ProfileId}");
            }

            layers.Add(layer);
        }

        // ---- 4. Compile under the ratchet. ----------------------------------------------------------------------------------
        var compiled = _compiler.Compile(layers);
        if (!compiled.IsCompiled)
        {
            var refusal = compiled.Refusal!;
            var code = refusal.Code == AgentProfileRefusalCode.NoFirmLayer
                ? AgentProfileResolutionCodes.NoProfile
                : AgentProfileResolutionCodes.ProfileInvalid;
            return Refuse(code, $"compile-refused:{refusal.Code}");
        }

        if (compiled.Violations.Count > 0)
        {
            _logger.LogDebug(
                "AgentProfileResolver: the ratchet refused {ViolationCount} lower-layer change(s) while compiling the caller's profile.",
                compiled.Violations.Count);
        }

        // Only rows that resolved to a profile are cached, so no refusal outlives the data that caused it.
        if (!fromCache && tenantId is not null)
        {
            await CacheLayersAsync(tenantId, cacheId, stored, ct).ConfigureAwait(false);
        }

        return new AgentProfileResolution
        {
            Profile = compiled.Profile,
            SystemUserId = systemUserId,
            Versions = stored.Layers
                .Select(l => new AgentProfileLayerVersion(l.Kind, l.ProfileId, l.VersionId, l.VersionNumber))
                .ToList(),
            Layers = layers,
        };
    }

    /// <inheritdoc />
    public async Task<AgentProfileToolAccessResult> ResolveToolAccessAsync(ClaimsPrincipal? caller, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(caller, matterId: null, cancellationToken).ConfigureAwait(false);
        return resolution.IsResolved
            ? AgentProfileToolAccessResult.Resolved(resolution.Profile.AllowedTools)
            : AgentProfileToolAccessResult.Refused(resolution.RefusalCode!);
    }

    /// <summary>
    /// The caller's layer rows: the cached copy when there is a usable one, otherwise the store. Throws only what the store throws; a
    /// cache failure is logged by type and the store is read.
    /// </summary>
    private async Task<(StoredProfileLayers Layers, bool FromCache)> ReadLayersAsync(
        string? tenantId, string cacheId, Guid systemUserId, Guid? matterId, CancellationToken ct)
    {
        if (tenantId is not null)
        {
            try
            {
                var cached = await _cache
                    .GetAsync<StoredProfileLayers>(tenantId, ProfileCacheResource, cacheId, ProfileCacheVersion, ct: ct)
                    .ConfigureAwait(false);
                if (IsCacheable(cached))
                {
                    return (cached!, true);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "AgentProfileResolver: the profile cache could not be read ({ExceptionType}); reading the store.", ex.GetType().Name);
            }
        }

        return (await _store.ReadLayersAsync(systemUserId, matterId, ct).ConfigureAwait(false), false);
    }

    /// <summary>
    /// The caller's write generation as a cache-key suffix: empty when the user has never written (or the token expired), <c>:{token}</c>
    /// after a write; null when the cache cannot answer, so the caller reads the store and caches nothing.
    /// </summary>
    private async Task<string?> ReadGenerationAsync(string tenantId, Guid systemUserId, CancellationToken ct)
    {
        try
        {
            var token = await _cache
                .GetAsync<string>(tenantId, ProfileGenerationResource, systemUserId.ToString("D"), ProfileCacheVersion, ct: ct)
                .ConfigureAwait(false);
            return string.IsNullOrEmpty(token) ? string.Empty : ":" + token;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AgentProfileResolver: the profile write generation could not be read ({ExceptionType}); reading the store.", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Caches rows that resolved to a profile. A cache failure is logged by type; the profile is still served.</summary>
    private async Task CacheLayersAsync(string tenantId, string cacheId, StoredProfileLayers stored, CancellationToken ct)
    {
        if (IsCacheable(stored))
        {
            try
            {
                await _cache
                    .SetAsync(tenantId, ProfileCacheResource, cacheId, ProfileCacheVersion, stored, ProfileCacheTtl, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "AgentProfileResolver: the profile cache could not be written ({ExceptionType}); the profile is still served.",
                    ex.GetType().Name);
            }
        }
    }

    /// <summary>
    /// A read worth caching, and a cached entry worth trusting: no fault, a firm layer, and every layer complete. A partial or
    /// corrupted entry is ignored (the store is read), never repaired.
    /// </summary>
    private static bool IsCacheable(StoredProfileLayers? layers) =>
        layers is { Layers: { } list, Faults: { Count: 0 } }
        && list.All(l => l is not null && l.LayerJson is not null && l.ProfileId != Guid.Empty && l.VersionId != Guid.Empty)
        && list.Any(l => l.Kind == ProfileLayerKind.Firm);

    private AgentProfileResolution Refuse(string code, string detail)
    {
        _logger.LogInformation("AgentProfileResolver: refused with {RefusalCode} ({Detail}).", code, detail);
        return AgentProfileResolution.Refused(code, detail);
    }

    /// <summary>A layer body, or null when it does not parse into a layer (never throws).</summary>
    internal static ProfileLayer? TryParse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ProfileLayer>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
