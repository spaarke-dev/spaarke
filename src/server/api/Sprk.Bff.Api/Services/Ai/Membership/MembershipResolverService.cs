// R3 Part 1 — User-Record Membership Resolution (orchestration implementation)
// Task 033 (2026-06-21): Implements IMembershipResolverService.
//
// Pipeline:
//   1. Cache lookup — key "tenant:{tid}:membership-resolved:{systemUserId:D}:{entityType}:{optionsHash}:v{n}"
//      TTL 2 min (was 5 — unified-access-control-r2 task 132; BFF team/BU/owner writes evict it).
//   2. Cache MISS:
//      a. IMembershipFieldDiscoveryService.DiscoverAsync(entityType) → descriptors
//      b. Filter descriptors by options.Roles + options.IdentityTypes (case-insensitive)
//      c. IIdentityNormalizationService.ResolveAsync(systemUserId) → PersonIdentity
//      d. Build a single FetchXml query against entityType — top-level <filter type="or">
//         with one <condition> per (descriptor, identity-value) pair. Use the
//         descriptor's IdentityType to select which PersonIdentity field(s) to bind
//         (e.g., SystemUser → SystemUserId; Team → each TeamId; Account → AccountId).
//      e. Execute via IGenericEntityService.RetrieveMultipleAsync(FetchExpression).
//      f. Materialize: dedupe ids, sort ascending, build byRole map by re-classifying
//         each result row against descriptors (a single Fetch returns the row's id +
//         all participating lookup fields; we read each descriptor's field and add
//         the row's id to that role's bucket if non-empty).
//      g. Apply paging: if matches > options.Limit, truncate ids[] and emit a
//         continuationToken (encoded skip + take using the deterministic sort).
//      h. Build MembershipResponse, cache it (2-min TTL) unless it was built over a FAULTED read (task 132),
//         return.
//
// Phase 1D (includeRelated) is ACCEPTED-BUT-IGNORED here — task 054 implements
// transitive expansion as a downstream layer that calls this service per parent +
// merges results.
//
// Failure isolation:
//   - DiscoverAsync throws (entity not found) → propagate (caller's input is invalid).
//   - IdentityNormalizationService throws OnlyOperationCanceledException; other
//     failures yield empty fields per the task 031 contract — and, since task 132, are RECORDED on the
//     identity, so a response built over a faulted identity is returned but NOT cached.
//   - Fetch query failure throws; the caller sees a 500/ProblemDetails from the
//     endpoint layer (task 035). No retries here — IRequestSender resiliency is
//     a deeper concern (ADR-016).
//   - Cache read/write failures fail-open (warn + continue).
//
// Reference: projects/spaarke-platform-foundations-r3/spec.md FR-1A.5 through
//            FR-1A.9; design.md Part 1 § "Endpoint contract"; ADR-009 (Redis 2-min
//            TTL since task 132); ADR-010 (interface as testing seam); ADR-013
//            (lives under Services/Ai/Membership/); ADR-016 (cache + retry pattern);
//            bff-extensions.md §A (BFF pre-merge checklist).

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.Membership.Models;

namespace Sprk.Bff.Api.Services.Ai.Membership;

/// <summary>
/// Default <see cref="IMembershipResolverService"/> implementation. Orchestrates
/// discovery + identity normalization + a single OR-joined FetchXml query to
/// resolve the rows of <c>entityType</c> a user is a member of, grouped by role.
/// Per-user results cached in Redis (2-min TTL since task 132; never when built over a faulted read).
/// </summary>
public sealed class MembershipResolverService : IMembershipResolverService
{
    /// <summary>
    /// Cache resource label (per ITenantCache contract). The on-wire key becomes
    /// <c>tenant:{tenantId}:membership-resolved:{systemUserId:D}:{entityType}:{optionsHash}:v{CacheVersion}</c>
    /// (with the configured <c>InstanceName</c> prepended by StackExchangeRedisCache).
    /// </summary>
    /// <remarks>
    /// Evicted per user and per entity type, across every tenant segment, by
    /// <see cref="IMembershipCacheInvalidator"/> (task 132) — the patterns are built from <see cref="ComposeCacheId"/>.
    /// </remarks>
    internal const string CacheResource = "membership-resolved";

    /// <summary>
    /// Cache schema version per ADR-009. Bumped to 4 (unified-access-control-r2 task 015,
    /// finding A-10 / spec FR-14) alongside the paging-determinism fix: the continuation-token
    /// format changed from a bare skip-count to a versioned <c>(page, paging-cookie)</c> pair,
    /// and page contents changed shape (a stable <c>&lt;order&gt;</c> + real page/count paging
    /// replaced the malformed top+page/count mix). Entries cached under the OLD query shape
    /// carry silently-truncated id sets, so they must be orphaned rather than served.
    /// <para>
    /// Prior bump: 3 (r5 2026-07-09) for the distinct='true' completeness fix.
    /// </para>
    /// <para>
    /// <b>Bumped 4 → 5 by task 132 (defect C12).</b> The key is unchanged, but entries written by the pre-fix code
    /// may be FAULT-derived (an empty response built over a failed team or systemuser read), so the version is what
    /// keeps them from being served after the deploy — the "bump REQUIRED" case below.
    /// </para>
    /// <para>
    /// <b>Bumped 5 → 6 by task 172 (GitHub #1011)</b> — the "bump REQUIRED" case below: the options hash is
    /// unchanged, but the query's semantics changed (the Owner column now also binds the caller's teams), so a
    /// pre-deploy entry would be served as a valid answer for up to <see cref="CacheTtl"/> with team-owned records
    /// missing from the <c>owner</c> role.
    /// </para>
    /// <para>
    /// <b>Bumped 6 → 7 by #2273</b> — the "bump REQUIRED" case below: the options hash is unchanged, but the
    /// query's semantics changed (the creator-person term now binds only on a table the BFF stamps, see
    /// <see cref="Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.IsStamped"/>), so a pre-deploy entry could
    /// carry rows matched on a forged <c>sprk_createdbyperson</c> and be served for up to <see cref="CacheTtl"/>.
    /// </para>
    /// <para>
    /// <b>Bumped 7 → 8 by task 032b-1b</b> — the "bump REQUIRED" case below: the options hash is unchanged, but the
    /// people-targeting query now also binds an invoice's <c>sprk_assignedto1/2</c> (<c>TargetingOnlyColumns</c>), so a
    /// pre-deploy entry would be served for up to <see cref="CacheTtl"/> without those invoices.
    /// </para>
    /// <para>
    /// <b>Bumped 8 → 9 by GitHub #2152</b> — the "bump REQUIRED" case below: the options hash is unchanged, but the
    /// related-records back-reference set no longer includes the four MUST audit lookups, so a pre-deploy entry would
    /// be served for up to <see cref="CacheTtl"/> with touch-history rows under <c>createdBy</c>/<c>modifiedBy</c> roles.
    /// </para>
    /// <para>
    /// <b>Bumped 9 → 10 by GitHub #4482</b>, for the same reason: three more mandatory exclusions (who published, re-dated or retired a
    /// Procedure or a rate card).
    /// </para>
    /// <para>
    /// ⚠️ <b>When a bump IS required, and when it is not</b> (stated 2026-09-17, task 043, because the
    /// question came up and the answer was non-obvious). This constant and
    /// <see cref="HashOptions"/> defend against two DIFFERENT failure modes, and only one of them needs
    /// a bump:
    /// </para>
    /// <list type="bullet">
    /// <item><b>Bump REQUIRED</b> when the cached VALUE's shape or the query's semantics change while
    /// the options-hash composition stays the same — because old entries then remain ADDRESSABLE under
    /// an unchanged key and will be served as valid answers. That is exactly the 3→4 case above: the
    /// key was identical, so only the version could orphan the silently-truncated id sets.</item>
    /// <item><b>Bump NOT required</b> when the change alters the options-hash composition itself, as
    /// task 043 did by adding <c>AccessConferringOnly</c> and <c>OrganizationIds</c> to
    /// <see cref="HashOptions"/>. Every post-change hash carries the new fields, so no running code can
    /// compute the key of a pre-change entry: they are unreachable and expire on their own TTL. The
    /// changed composition IS the orphaning mechanism, and a bump would be redundant.</item>
    /// </list>
    /// <para>
    /// The distinction matters in the unsafe direction: getting it wrong the FIRST way serves a stale
    /// answer to a new question, which on this path means serving an unfiltered descriptor set to an
    /// authorization decision.
    /// </para>
    /// </summary>
    internal const int CacheVersion = 10;

    /// <summary>
    /// Per-user cache TTL: 2 minutes (was 5) — task 132, owner rounds 3 R3/R4 (access changes take effect in
    /// minutes, ≤ 5). Stacked on the identity TTL it bounds an owner or team change made OUTSIDE the BFF at
    /// 2 + 2 = 4 minutes; BFF writes evict both (<see cref="IMembershipCacheInvalidator"/>).
    /// </summary>
    internal static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    private readonly IMembershipFieldDiscoveryService _discovery;
    private readonly IIdentityNormalizationService _identity;
    private readonly IDataverseService _dataverse;
    private readonly ITenantCache _cache;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly MembershipOptions _options;
    private readonly ILogger<MembershipResolverService> _logger;

    public MembershipResolverService(
        IMembershipFieldDiscoveryService discovery,
        IIdentityNormalizationService identity,
        IDataverseService dataverse,
        ITenantCache cache,
        IOptions<MembershipOptions> options,
        ILogger<MembershipResolverService> logger,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _discovery = discovery;
        _identity = identity;
        _dataverse = dataverse;
        _cache = cache;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
        _options = options.Value; // Consumed by the access-conferring column registry filter
                                  // (ADR-034 A1 / FR-24, NFR-05) — ResolveByContactAsync always;
                                  // ResolveAsync when AccessConferringOnly is requested. Resolving
                                  // here surfaces binding errors at construction, not first call.
    }

    /// <summary>
    /// Resolves the tenant ID for tenant-scoped cache keys (FR-05).
    /// Reads the AAD <c>tid</c> claim from the current HttpContext per ADR-028;
    /// falls back to <c>"anonymous"</c> when no HttpContext is available (e.g.,
    /// background-job invocations or unit tests). Mirrors the RecordSearchService
    /// precedent.
    /// </summary>
    private string GetTenantId()
        => _httpContextAccessor?.HttpContext?.User?.FindFirst("tid")?.Value
            ?? _httpContextAccessor?.HttpContext?.User?.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value
            ?? "anonymous";

    /// <inheritdoc/>
    public async Task<MembershipResponse> ResolveAsync(
        Guid systemUserId,
        string entityType,
        MembershipResolveOptions? options,
        CancellationToken ct)
    {
        if (systemUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "systemUserId must not be Guid.Empty.",
                nameof(systemUserId));
        }
        if (string.IsNullOrWhiteSpace(entityType))
        {
            throw new ArgumentException(
                "entityType must not be null, empty, or whitespace.",
                nameof(entityType));
        }

        ct.ThrowIfCancellationRequested();

        var normalizedEntity = entityType.Trim().ToLowerInvariant();
        var effectiveOptions = options ?? new MembershipResolveOptions();

        // ADR-034 A3 (task 152): the people-targeting surface and the authorization surface answer different
        // questions ("who is this record FOR" vs "who may ACCESS it"). A caller asking for both has a bug; merging
        // them silently would hand one of the two consumers the other's descriptor set. Rejected before any I/O.
        if (effectiveOptions.PeopleTargeting && effectiveOptions.AccessConferringOnly)
        {
            throw new ArgumentException(
                "MembershipResolveOptions.PeopleTargeting and AccessConferringOnly are mutually exclusive: the "
                + "people-targeting surface selects records FOR a person, the access-conferring surface decides "
                + "ACCESS. Request one or the other.",
                nameof(options));
        }

        // ── R3 Part 1D — pre-validate includeRelated for >1-hop syntax ─────
        // FR-1D.2 / Q3 (owner 2026-06-20): max chain depth is 1 hop. Reject
        // explicit chain syntax (e.g., "documents.events") at the front door
        // before any I/O — depth violations are caller errors, not server
        // errors, so the endpoint surfaces them as 400 BadRequest.
        if (effectiveOptions.IncludeRelated is { Count: > 0 } preflight)
        {
            foreach (var entry in preflight)
            {
                if (string.IsNullOrWhiteSpace(entry))
                {
                    continue;
                }
                var trimmed = entry.Trim();
                if (trimmed.Contains('.', StringComparison.Ordinal) ||
                    trimmed.Contains('/', StringComparison.Ordinal))
                {
                    throw new MembershipDepthExceededException(
                        offendingEntry: trimmed,
                        reasonTag: "explicit-chain-syntax",
                        message: $"includeRelated entry '{trimmed}' uses chain syntax that " +
                                 "exceeds the 1-hop maximum. Each entry must name a single " +
                                 "related entity (e.g., 'sprk_document'); chained syntax " +
                                 "such as 'sprk_document.sprk_event' is not supported.");
                }
            }
        }

        // ── Cache lookup ────────────────────────────────────────────────────
        var tenantId = GetTenantId();
        // Task 132 integration residual: a table an Assign cascade re-owns silently is never cached (null id = no read,
        // no write) — see CachesEntityType.
        var cacheId = CachesEntityType(normalizedEntity) ? BuildCacheId(systemUserId, normalizedEntity, effectiveOptions) : null;
        var cached = await TryGetFromCacheAsync(tenantId, cacheId, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            _logger.LogDebug(
                "MembershipResolverService cache HIT for systemUserId={SystemUserId} entity={EntityType}",
                systemUserId, normalizedEntity);
            return cached;
        }

        var sw = Stopwatch.StartNew();
        _logger.LogDebug(
            "MembershipResolverService cache MISS for systemUserId={SystemUserId} entity={EntityType} — resolving",
            systemUserId, normalizedEntity);

        // ── R3 Part 1D — log requested transitive expansion ────────────────
        // The actual resolution happens after the primary resolution below so
        // we have the matched primary ids[] to join from. Validation already
        // ran above (explicit chain syntax → MembershipDepthExceededException).
        var includeRelatedList = effectiveOptions.IncludeRelated;
        if (includeRelatedList is { Count: > 0 } requested)
        {
            _logger.LogDebug(
                "MembershipResolverService: includeRelated={IncludeRelated} requested for systemUserId={SystemUserId} entity={EntityType} (Phase 1D transitive expansion)",
                string.Join(",", requested), systemUserId, normalizedEntity);
        }

        // ── a) Discovery ────────────────────────────────────────────────────
        var discovery = await _discovery.DiscoverAsync(normalizedEntity, ct).ConfigureAwait(false);

        // ADR-034 Amendment A1 / spec FR-24 (unified-access-control-r2 task 041): when the caller opts
        // in via AccessConferringOnly, apply the SAME registry filter ResolveByContactAsync always
        // applies — BEFORE the Roles/IdentityTypes narrowing below, mirroring that method's order.
        // Default false (the untouched path) makes this line a no-op — candidateFields IS
        // discovery.DiscoveredFields, the same reference — so scoping output stays byte-identical to
        // pre-task-041 behavior (AC pinned by ResolveAsync_AccessConferringOnlyDefaultsFalse_* tests).
        // includePlatformOwnership: true — the SYSTEMUSER plane, the only plane where owning a record is
        // possible (task 043 C-1, owner decision 2026-09-17). See PlatformOwnershipColumns.
        // ADR-034 A3 (task 152): the PEOPLE-TARGETING surface — person terms only (human createdby, user-valued
        // owner, registry Contact-typed "Assigned *" columns). See FilterToPeopleTargetingTermsAsync.
        IReadOnlyList<MembershipDescriptor> candidateFields;

        // Task 132 (C12): true when this response is built over a read that could not be completed — the identity (any
        // faulted sub-read) or, on the people-targeting surface, the human/application-user check. Such a response is
        // returned to this request unchanged (fail soft, as before) and is NEVER cached: caching it is what kept a team
        // read's failure hiding every team-owned record for the identity TTL plus this one.
        var faulted = false;
        if (effectiveOptions.AccessConferringOnly)
        {
            candidateFields = FilterToAccessConferringRoles(
                normalizedEntity, discovery.DiscoveredFields, includePlatformOwnership: true);
        }
        else if (effectiveOptions.PeopleTargeting)
        {
            (candidateFields, var createdByUnreadable) = await FilterToPeopleTargetingTermsAsync(
                normalizedEntity, systemUserId, discovery.DiscoveredFields, ct).ConfigureAwait(false);
            faulted |= createdByUnreadable;
        }
        else
        {
            candidateFields = discovery.DiscoveredFields;
        }
        var descriptors = FilterDescriptors(candidateFields, effectiveOptions);

        // ── c) Identity normalization (started in parallel with discovery
        //     would also be valid, but discovery is typically cache-hot;
        //     sequential keeps the failure-flow simpler).
        var identity = await _identity.ResolveAsync(systemUserId, ct).ConfigureAwait(false);
        faulted |= identity.IsFaulted;

        if (effectiveOptions.PeopleTargeting
            && identity.ContactId is null
            && descriptors.Any(d => string.Equals(d.IdentityType, "Contact", StringComparison.OrdinalIgnoreCase)))
        {
            // ADR-034 A3 / C7: the "Assigned *" term binds ONLY through the caller's linked contact (task 141).
            // With no link it binds nothing — there is deliberately no email, UPN or name fallback (that is the C7
            // hijack path). Created By and personal ownership still apply. BuildFetchXml also emits the per-column
            // member_skipped warning below; this line names the surface so the gap is queryable on its own.
            _logger.LogWarning(
                "member_skipped: matter={MatterId} contact={ContactId} role={Role} reason={Reason} field={Field}",
                normalizedEntity,
                systemUserId,
                "assigned*",
                "people_targeting_no_linked_contact",
                "*");
        }

        // Empty descriptors → no matching rows (return empty response, NOT error).
        if (descriptors.Count == 0)
        {
            _logger.LogDebug(
                "MembershipResolverService: no membership-bearing fields after filtering for " +
                "entity={EntityType} (descriptors={DescriptorCount}, roles={RolesFilter}, " +
                "identityTypes={IdentityTypesFilter}) — returning empty response",
                normalizedEntity,
                discovery.DiscoveredFields.Count,
                effectiveOptions.Roles is null ? "all" : string.Join(",", effectiveOptions.Roles),
                effectiveOptions.IdentityTypes is null ? "all" : string.Join(",", effectiveOptions.IdentityTypes));

            // No primary ids → transitive map is also empty (but shape-preserved
            // so clients see "requested but none matched"). Validation still
            // runs so unknown related entities are reported even when primary
            // resolution returns nothing.
            var emptyTransitive = includeRelatedList is { Count: > 0 }
                ? await ResolveTransitiveAsync(
                        normalizedEntity,
                        primaryIds: Array.Empty<Guid>(),
                        includeRelated: includeRelatedList,
                        ct).ConfigureAwait(false)
                : null;
            var emptyResponse = BuildEmptyResponse(normalizedEntity, identity, descriptors, emptyTransitive);
            await TrySetCacheUnlessFaultedAsync(tenantId, cacheId, emptyResponse, faulted, systemUserId, ct).ConfigureAwait(false);
            return emptyResponse;
        }

        // ── d) Build FetchXml ──────────────────────────────────────────────
        // Strategy: <fetch count='{limit}' page='{n}' [paging-cookie]> selecting the row id
        // + each descriptor's lookup field, ordered by the primary id, with OR-joined
        // conditions over (field, identity-value). See BuildFetchXml for the A-10 rationale.
        var effectiveLimit = ClampLimit(effectiveOptions.Limit);
        var cursor = DecodeContinuation(effectiveOptions.ContinuationToken);
        var (fetchXml, fetchSummary) = BuildFetchXml(
            normalizedEntity,
            descriptors,
            identity,
            effectiveLimit,
            cursor,
            systemUserId);

        if (fetchSummary.ConditionCount == 0)
        {
            // No identity values matched the descriptor identity-types (e.g., user
            // has no contact, no teams, no organizations and all descriptors target
            // Contact/Team/Organization). Empty response — not an error.
            _logger.LogDebug(
                "MembershipResolverService: zero conditions built for entity={EntityType} " +
                "(descriptors={DescriptorCount}, but no identity values matched) — returning empty",
                normalizedEntity, descriptors.Count);

            var emptyTransitive = includeRelatedList is { Count: > 0 }
                ? await ResolveTransitiveAsync(
                        normalizedEntity,
                        primaryIds: Array.Empty<Guid>(),
                        includeRelated: includeRelatedList,
                        ct).ConfigureAwait(false)
                : null;
            var emptyResponse = BuildEmptyResponse(normalizedEntity, identity, descriptors, emptyTransitive);
            await TrySetCacheUnlessFaultedAsync(tenantId, cacheId, emptyResponse, faulted, systemUserId, ct).ConfigureAwait(false);
            return emptyResponse;
        }

        // ── e) Execute query ────────────────────────────────────────────────
        var fetch = new FetchExpression(fetchXml);
        var entityCollection = await _dataverse
            .RetrieveMultipleAsync(fetch, ct)
            .ConfigureAwait(false);

        // ── f) Materialize: dedupe + sort + byRole map ──────────────────────
        var (ids, byRole) = MaterializeResults(entityCollection, descriptors);

        // ── g) Paging — emit continuationToken if more rows exist ──────────
        var nextToken = BuildNextContinuationToken(
            entityCollection, cursor, effectiveLimit, normalizedEntity);

        // ── R3 Part 1D — transitive expansion (only when requested) ────────
        // Validation + per-related-entity FetchXml join. Throws
        // MembershipDepthExceededException if a requested related entity has
        // no 1-hop Lookup back to the primary entity (FR-1D.2 / Q3).
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<Guid>>>? relatedByRole = null;
        if (includeRelatedList is { Count: > 0 })
        {
            relatedByRole = await ResolveTransitiveAsync(
                normalizedEntity,
                primaryIds: ids,
                includeRelated: includeRelatedList,
                ct).ConfigureAwait(false);
        }

        // ── h) Build + cache response ───────────────────────────────────────
        var expiresAt = DateTimeOffset.UtcNow.Add(CacheTtl);
        var response = new MembershipResponse(
            EntityType: normalizedEntity,
            PersonIdentity: identity,
            Ids: ids,
            ByRole: byRole,
            Count: ids.Count,
            CacheExpiresAt: expiresAt,
            ContinuationToken: nextToken,
            RelatedByRole: relatedByRole);

        await TrySetCacheUnlessFaultedAsync(tenantId, cacheId, response, faulted, systemUserId, ct).ConfigureAwait(false);

        sw.Stop();
        _logger.LogInformation(
            "MembershipResolverService resolved systemUserId={SystemUserId} entity={EntityType} " +
            "in {ElapsedMs}ms (descriptors={DescriptorCount}, conditions={ConditionCount}, " +
            "rows={RowCount}, roles={RoleCount}, page={Page}, hasMore={HasMore}, relatedEntities={RelatedCount})",
            systemUserId, normalizedEntity, sw.ElapsedMilliseconds,
            descriptors.Count, fetchSummary.ConditionCount, ids.Count, byRole.Count,
            cursor.Page, nextToken is not null,
            relatedByRole?.Count ?? 0);

        return response;
    }

    /// <inheritdoc/>
    public async Task<MembershipResponse> ResolveByContactAsync(
        Guid contactId,
        string entityType,
        MembershipResolveOptions? options,
        CancellationToken ct)
    {
        if (contactId == Guid.Empty)
        {
            throw new ArgumentException(
                "contactId must not be Guid.Empty.",
                nameof(contactId));
        }
        if (string.IsNullOrWhiteSpace(entityType))
        {
            throw new ArgumentException(
                "entityType must not be null, empty, or whitespace.",
                nameof(entityType));
        }

        ct.ThrowIfCancellationRequested();

        var normalizedEntity = entityType.Trim().ToLowerInvariant();
        var effectiveOptions = options ?? new MembershipResolveOptions();

        // ── Contact-only principal (ADR-034 Path C — no systemuser) ─────────
        // A PersonIdentity carrying the contactId and, when the caller supplies them, the
        // organizations that contact actively belongs to. SystemUserId is Guid.Empty so
        // BuildFetchXml's SystemUser branch (and the Team/BusinessUnit/Account branches) emit
        // zero conditions (AppendCondition guards Guid.Empty; those identity collections are
        // empty). So exactly two branches can bind — Contact, and Organization when org ids were
        // supplied — and we further constrain the descriptors to the access-conferring registry
        // below, so this path can NEVER resolve via a non-registry or adverse lookup. We
        // deliberately bypass IIdentityNormalizationService (which is hard-keyed to a
        // systemuserid) — that is exactly the gap this entry point closes.
        //
        // ORG EXPANSION (design §4.5 term 4 / FR-24 + FR-25, task 043): binding org ids is what
        // makes registry-listed org-typed descriptors emit conditions at all. Before this, the
        // identity's OrganizationIds was always empty here, so those descriptors survived the
        // registry filter and then matched nothing — investigation 02 §3's "org-typed descriptors
        // emit zero conditions today".
        //
        // ⚠️ The ids are the CALLER's to resolve, and the caller is expected to pair them with
        // IdentityTypes: ["Organization"] when it wants the org-derived records ALONE. ContactId is
        // bound unconditionally on this path, so an unnarrowed call with org ids returns the UNION
        // of contact- and org-derived records with no way to tell them apart — and the evaluator
        // credits org-derived records at the ORGANIZATION's baseline, which would then be applied
        // to the contact's own assignments too. See MembershipResolveOptions.OrganizationIds.
        var identity = new PersonIdentity(
            SystemUserId: Guid.Empty,
            ContactId: contactId,
            OrganizationIds: effectiveOptions.OrganizationIds);

        // ── Cache lookup (contact-namespaced id, disjoint from systemuser path) ─
        var tenantId = GetTenantId();
        var cacheId = CachesEntityType(normalizedEntity) ? BuildContactCacheId(contactId, normalizedEntity, effectiveOptions) : null;
        var cached = await TryGetFromCacheAsync(tenantId, cacheId, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            _logger.LogDebug(
                "MembershipResolverService (contact) cache HIT for contactId={ContactId} entity={EntityType}",
                contactId, normalizedEntity);
            return cached;
        }

        var sw = Stopwatch.StartNew();
        _logger.LogDebug(
            "MembershipResolverService (contact) cache MISS for contactId={ContactId} entity={EntityType} — resolving",
            contactId, normalizedEntity);

        // ── a) Discovery → access-conferring allowlist → options filter ─────
        // The allowlist filter runs FIRST (security-load-bearing, NFR-05): it
        // reduces the discovered set to ONLY the convention-matching, non-excluded
        // contact roles before any options narrowing. Reuses the SAME metadata
        // discovery mechanism as the systemuser path — no second discovery engine.
        var discovery = await _discovery.DiscoverAsync(normalizedEntity, ct).ConfigureAwait(false);
        // includePlatformOwnership: FALSE — a contact can never own a Dataverse record, so ownership
        // descriptors would bind nothing here and merely widen the query (task 043 C-1; NFR-05, pinned
        // by ResolveByContactAsync_AllowlistedAssignedContactRole_ReturnsMatchingRecords).
        var allowlisted = FilterToAccessConferringRoles(
            normalizedEntity, discovery.DiscoveredFields, includePlatformOwnership: false);
        var descriptors = FilterDescriptors(allowlisted, effectiveOptions);

        // No access-conferring contact roles → empty response (NOT an error).
        if (descriptors.Count == 0)
        {
            _logger.LogDebug(
                "MembershipResolverService (contact): no access-conferring contact roles for " +
                "entity={EntityType} (discovered={DiscoveredCount}, allowlisted={AllowlistedCount}) — " +
                "returning empty response",
                normalizedEntity, discovery.DiscoveredFields.Count, allowlisted.Count);

            var emptyResponse = BuildEmptyResponse(normalizedEntity, identity, descriptors);
            await TrySetCacheAsync(tenantId, cacheId, emptyResponse, ct).ConfigureAwait(false);
            return emptyResponse;
        }

        // ── b) Build FetchXml via the EXISTING engine (reuse, not fork) ─────
        var effectiveLimit = ClampLimit(effectiveOptions.Limit);
        var cursor = DecodeContinuation(effectiveOptions.ContinuationToken);
        var (fetchXml, fetchSummary) = BuildFetchXml(
            normalizedEntity,
            descriptors,
            identity,
            effectiveLimit,
            cursor,
            systemUserId: Guid.Empty);

        if (fetchSummary.ConditionCount == 0)
        {
            // Should not happen (every allowlisted descriptor is Contact-typed and
            // ContactId is non-empty), but preserve the systemuser path's fail-soft
            // contract rather than issuing a match-nothing query.
            _logger.LogDebug(
                "MembershipResolverService (contact): zero conditions built for entity={EntityType} — returning empty",
                normalizedEntity);

            var emptyResponse = BuildEmptyResponse(normalizedEntity, identity, descriptors);
            await TrySetCacheAsync(tenantId, cacheId, emptyResponse, ct).ConfigureAwait(false);
            return emptyResponse;
        }

        // ── c) Execute + materialize (shared helpers) ───────────────────────
        var fetch = new FetchExpression(fetchXml);
        var entityCollection = await _dataverse
            .RetrieveMultipleAsync(fetch, ct)
            .ConfigureAwait(false);

        var (ids, byRole) = MaterializeResults(entityCollection, descriptors);

        var nextToken = BuildNextContinuationToken(
            entityCollection, cursor, effectiveLimit, normalizedEntity);

        // ── d) Build + cache response. RelatedByRole stays null — the
        // contact-anchored path does not do transitive expansion (task 022
        // composes membership sources; this entry point's shape is stable).
        var response = new MembershipResponse(
            EntityType: normalizedEntity,
            PersonIdentity: identity,
            Ids: ids,
            ByRole: byRole,
            Count: ids.Count,
            CacheExpiresAt: DateTimeOffset.UtcNow.Add(CacheTtl),
            ContinuationToken: nextToken,
            RelatedByRole: null);

        await TrySetCacheAsync(tenantId, cacheId, response, ct).ConfigureAwait(false);

        sw.Stop();
        _logger.LogInformation(
            "MembershipResolverService (contact) resolved contactId={ContactId} entity={EntityType} " +
            "in {ElapsedMs}ms (allowlistedRoles={DescriptorCount}, conditions={ConditionCount}, rows={RowCount})",
            contactId, normalizedEntity, sw.ElapsedMilliseconds,
            descriptors.Count, fetchSummary.ConditionCount, ids.Count);

        return response;
    }

    // ── Access-conferring column registry (ADR-034 Amendment A1 / spec FR-24 — security-load-bearing,
    //    NFR-05) ────────────────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// Reduces discovered descriptors to ONLY the access-conferring columns registered for
    /// <paramref name="entityType"/> — consumed by the systemuser-plane opt-in gate
    /// (<see cref="ResolveAsync"/>, when <see cref="MembershipResolveOptions.AccessConferringOnly"/> is
    /// requested) AND the contact-anchored entry point (<see cref="ResolveByContactAsync"/>,
    /// unconditionally). A descriptor qualifies when ALL hold:
    ///   (1) <paramref name="entityType"/> has a registry entry naming its
    ///       <see cref="MembershipDescriptor.Field"/> (<see cref="MembershipOptions.AccessConferringRoles"/>);
    ///   (2) that entry's declared identity type is <c>Contact</c> or <c>Organization</c> — the two
    ///       identity types the registry covers per ADR-034 Amendment A1 (org-typed lookups are
    ///       allow-listed too, closing the disclosure where unrestricted org expansion would confer
    ///       access from ANY organization referenced on the record, including opposing counsel);
    ///   (3) that declared type matches what live metadata discovery ACTUALLY resolved for the field
    ///       (<see cref="MembershipDescriptor.IdentityType"/>) — a mismatch is a stale/malformed entry.
    /// Conferral is registry membership ONLY — there is no naming-convention fallback; the prefix check
    /// is DELETED, not layered under the registry. An entity with NO registry entries (or an empty list)
    /// confers NOTHING (fail-closed, spec NFR-01); a malformed entry (missing field, unsupported
    /// identity type, or a declared type that disagrees with live discovery) is logged and ignored —
    /// never widened. Adding a conferring column is therefore a reviewed registry edit; renaming a
    /// column — or a maker naming a brand-new column to merely LOOK like an assignment field — has zero
    /// effect on access, because only an explicit registry entry does.
    /// </summary>
    /// <summary>
    /// The Dataverse PLATFORM ownership columns, which confer access structurally rather than by
    /// registry entry (owner decision 2026-09-17 — task 043 finding C-1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// 🔴 <b>Restoring these is not a convenience; omitting them caused a production outage once
    /// already.</b> <c>MembershipFieldDiscoveryService</c>'s own rationale block records R7 W12 task 130
    /// (2026-06-30): <i>"sprk_matter resolved rows=0 for a user who owns 44 matters via ownerid …
    /// verified via raw SQL. Only ownerid matches those 44 rows for that user; the assigned* fields do
    /// not."</i> Task 043's registry filter would have reproduced that exact symptom on the systemuser
    /// plane, because the registry can only declare Contact/Organization types.
    /// </para>
    /// <para>
    /// ⚠️ <b>Team ownership arrives through BOTH <c>owningteam</c> and, since task 172 (GitHub #1011),
    /// <c>ownerid</c></b> — records in this deployment are owned primarily at team / business-unit level
    /// (owner, 2026-09-17; D-11, 2026-09-22). Until task 172, discovery bound only the FIRST target of
    /// the polymorphic Owner column (<c>systemuser</c>), so <c>ownerid</c> was compared against the
    /// caller's own <c>SystemUserId</c> only and a team-owned record matched through <c>owningteam</c>
    /// alone. Discovery now emits <c>ownerid</c> as SystemUser AND Team; both descriptors pass here by
    /// NAME. On a team-owned row <c>owningteam</c> = <c>ownerid</c> (platform-maintained), so on a table
    /// where <c>owningteam</c> is discovered the Team leg of <c>ownerid</c> selects exactly the rows
    /// <c>owningteam</c> already selects — the access set is unchanged; what changes is that the Owner
    /// column's own role (<c>owner</c>) now carries them, for callers that narrow by role or identity type.
    /// </para>
    /// <para>
    /// Residual worth knowing: <c>TeamIds</c> comes from the <c>teammembership</c> query in
    /// <c>IdentityNormalizationService</c>, which fails <b>soft</b> to an empty list ("TeamIds will be
    /// empty"). So on team-owned records a transient failure of that read is indistinguishable from "no
    /// access" — the same read-fault-looks-like-absence shape recorded as ISS-019.
    /// </para>
    /// </remarks>
    private static readonly HashSet<string> PlatformOwnershipColumns =
        new(StringComparer.OrdinalIgnoreCase) { "ownerid", "owningteam", "owningbusinessunit" };

    /// <param name="includePlatformOwnership">
    /// Whether <see cref="PlatformOwnershipColumns"/> may confer. <c>true</c> on the SYSTEMUSER plane
    /// only; <c>false</c> on the contact plane.
    /// <para>
    /// ⚠️ <b>Not a toggle — a plane invariant, and a pre-existing test caught it being violated.</b> A
    /// contact can never own a Dataverse record, so on the contact plane these descriptors bind nothing
    /// (<c>SystemUserId</c> is <see cref="Guid.Empty"/>, <c>TeamIds</c> empty, <c>BusinessUnitId</c>
    /// null) and admitting them only widens the descriptor set and the emitted FetchXml. When task 043
    /// first added the ownership allowance unconditionally,
    /// <c>ResolveByContactAsync_AllowlistedAssignedContactRole_ReturnsMatchingRecords</c> failed with
    /// <c>ByRole</c> = <c>{["owner"] = {empty}, ["assignedAttorney"] = {…}}</c> — the role present and
    /// contributing zero records — against its own reason, "SystemUser lookups are not access-conferring
    /// on the contact path" (NFR-05). Keeping this <c>false</c> there preserves the contact plane's
    /// byte-identical output, which several tests deliberately pin.
    /// </para>
    /// </param>
    private IReadOnlyList<MembershipDescriptor> FilterToAccessConferringRoles(
        string entityType,
        IReadOnlyList<MembershipDescriptor> discovered,
        bool includePlatformOwnership)
    {
        if (discovered.Count == 0)
        {
            return Array.Empty<MembershipDescriptor>();
        }

        var registry = _options.AccessConferringRoles ?? new AccessConferringRegistry();
        registry.Entities.TryGetValue(entityType, out var columns);

        // An entity absent from the registry confers nothing via the maker-authored axis (fail-closed,
        // NFR-01) — but it still confers through PLATFORM OWNERSHIP below, so this is no longer an
        // early return. Ownership is not a registry concern; see PlatformOwnershipColumns.
        columns ??= new List<AccessConferringColumn>();

        // Validate + index the registry's declared columns for this entity. A malformed entry (blank
        // Field, or an IdentityType outside {Contact, Organization}) is logged and dropped here — never
        // widened, per NFR-01. NOTE: the Contact/Organization restriction applies to the REGISTRY only.
        // The ownership axis is admitted structurally, not by declaring a type here.
        var byField = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in columns)
        {
            if (string.IsNullOrWhiteSpace(column.Field))
            {
                _logger.LogWarning(
                    "MembershipResolverService: malformed AccessConferringRoles entry for entity={EntityType} " +
                    "(blank Field) — ignored (fail-closed, never widened).",
                    entityType);
                continue;
            }
            if (!string.Equals(column.IdentityType, "Contact", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(column.IdentityType, "Organization", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "MembershipResolverService: malformed AccessConferringRoles entry for entity={EntityType} " +
                    "field={Field}: IdentityType={IdentityType} is neither Contact nor Organization — " +
                    "ignored (fail-closed, never widened).",
                    entityType, column.Field, column.IdentityType);
                continue;
            }
            byField[column.Field.Trim()] = column.IdentityType.Trim();
        }

        var result = new List<MembershipDescriptor>(discovered.Count);
        foreach (var d in discovered)
        {
            if (string.IsNullOrWhiteSpace(d.Field))
            {
                continue;
            }

            // ── PLATFORM OWNERSHIP — admitted structurally, ahead of the registry ──────────────────
            // Owner/team/business-unit ownership confers access without a registry entry, and MUST:
            // being the owner IS Dataverse access, which is the very thing this filter is approximating
            // until the FR-20 impersonated read (task 036) replaces it with Dataverse's own answer.
            //
            // Why these three are NOT a registry concern (owner decision 2026-09-17, task 043 C-1):
            // FR-24's entire rationale is that a MAKER-AUTHORED lookup must not confer by naming
            // accident — a rename could silently grant access, so conferral needs a reviewed entry.
            // `ownerid` / `owningteam` / `owningbusinessunit` are platform-maintained system columns,
            // fixed by the Dataverse data model (see MembershipFieldDiscoveryService's
            // OwnerAttributeTargets, "fixed ... regardless of solution / entity"). Nobody can rename
            // their way into them, so there is nothing for a review to protect against — and requiring
            // an entry made them INEXPRESSIBLE, because the loop above rejects any declared type
            // outside {Contact, Organization} as malformed.
            //
            // 🔴 What this deliberately does NOT do: admit every SystemUser/Team/BusinessUnit-typed
            // lookup. A maker-authored `sprk_reviewer → systemuser` still confers nothing without a
            // reviewed entry — otherwise register A-8's over-inclusion returns through a different
            // door. The allowance is keyed on the three platform NAMES, not on the identity type.
            // Pinned by ResolveAsync_AccessConferringOnly_MakerAuthoredSystemUserLookup_ConfersNothing.
            if (includePlatformOwnership && PlatformOwnershipColumns.Contains(d.Field.Trim()))
            {
                result.Add(d);
                continue;
            }

            if (!byField.TryGetValue(d.Field.Trim(), out var registeredType))
            {
                // Not in the registry — the FR-24 default. Adverse fields (opposing-counsel lookups),
                // account-typed lookups, maker-authored systemuser/team-typed lookups, and any column
                // nobody has reviewed onto the registry all end here, regardless of how their name
                // reads. (Platform ownership is the one exception, handled immediately above.)
                continue;
            }

            if (!string.Equals(registeredType, d.IdentityType, StringComparison.OrdinalIgnoreCase))
            {
                // Task 172 (#1011): discovery emits one descriptor per matched identity type of a POLYMORPHIC
                // column. When ANOTHER descriptor of this same field carries the registered type, this one is
                // simply the column's other type — dropped (only the registered type confers; never widened),
                // and not a stale entry, so no warning.
                if (discovered.Any(other => !ReferenceEquals(other, d)
                        && string.Equals(other.Field?.Trim(), d.Field.Trim(), StringComparison.OrdinalIgnoreCase)
                        && string.Equals(other.IdentityType, registeredType, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // The registry's assertion about this column's type disagrees with what live discovery
                // just resolved (e.g. the column's target table changed since the registry was last
                // reviewed). Malformed/stale — log and ignore rather than trust either side blindly.
                _logger.LogWarning(
                    "MembershipResolverService: AccessConferringRoles entry for entity={EntityType} " +
                    "field={Field} declares IdentityType={RegisteredType} but live discovery resolved " +
                    "{ActualType} — entry ignored (fail-closed, never widened).",
                    entityType, d.Field, registeredType, d.IdentityType);
                continue;
            }

            result.Add(d);
        }
        return result;
    }

    // ── People-targeting surface (ADR-034 Amendment A3 — unified-access-control-r2 task 152) ─────────────────
    /// <summary>
    /// The user-valued ownership columns that name exactly ONE person. <c>ownerid</c> is polymorphic: on a
    /// team-owned row it holds the team's id, so the SystemUser binding (the caller's own id) never matches it — a
    /// team-owned row is never selected through ownership. <c>owninguser</c> is user-only by construction.
    /// <para>
    /// Since task 172 (GitHub #1011) discovery emits <c>ownerid</c> TWICE — SystemUser and Team. Only the SystemUser
    /// descriptor is admitted here (the check below is on the name AND the identity type); the Team descriptor falls
    /// through and selects nothing, so this surface stays exactly what ADR-034 A3 fixed.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> PersonOwnershipColumns =
        new(StringComparer.OrdinalIgnoreCase) { "ownerid", "owninguser" };

    /// <summary>The Created By column admitted on the people-targeting surface for a HUMAN caller only.</summary>
    internal const string CreatedByAttribute = "createdby";

    /// <summary>Role name the people-targeting surface reports Created By matches under.</summary>
    internal const string CreatedByRole = "createdBy";

    /// <summary>
    /// unified-access-control-r2 task 147 r1 (owner round 28 item 1): the person who asked for a row the BFF created as the
    /// APPLICATION — <c>sprk_createdbyperson</c>. "Every reader of who created it uses RecordCreatorPerson (createdbyperson,
    /// else createdby)": a to-do, event, memo or document the browser now creates through the BFF has the application as its
    /// <c>createdby</c>, so without this term it would drop out of its creator's briefing.
    /// </summary>
    internal const string CreatorPersonAttribute = Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.Column;

    /// <summary>
    /// Reduces discovered descriptors to the PERSON terms of the people-targeting surface (owner decisions round 2
    /// item 9 + Q8; round 3 D1): a record is FOR a person when that person CREATED it (a human <c>createdby</c>), is
    /// NAMED in one of its registry-listed Contact-typed "Assigned *" columns, or personally OWNS it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything else selects NOTHING here: <c>owningteam</c>, <c>owningbusinessunit</c>, and every Team-,
    /// BusinessUnit-, Organization- or Account-typed descriptor. A business unit's DEFAULT team contains every user
    /// in the unit (teammembership carries no <c>isdefault</c> exclusion), so admitting <c>owningteam</c> would put
    /// every team- or BU-owned matter in every same-BU user's briefing — the defect this surface closes. Team and BU
    /// ownership keep granting ACCESS on the authorization surface (A1.1, untouched).
    /// </para>
    /// <para>
    /// <c>createdby</c> is globally excluded by discovery (ADR-034 MUST — touch-history, not association) and is
    /// SYNTHESIZED here, on this surface only (A3, CLAUDE.md §6.5 path B). It binds only when the caller is a human:
    /// every BFF-created row has the BFF application user as Created By, so binding it for that user would hand it
    /// the set of everything the BFF ever created. Unknown (the systemuser row is unreadable) is treated as
    /// not-a-person — the term binds nothing and a warning is logged.
    /// </para>
    /// <para>
    /// Maker-authored SystemUser lookups (e.g. a <c>sprk_reviewer → systemuser</c>) are NOT person terms here: the
    /// owner named Created By, Assigned To and personal ownership, and nothing else. Adding one is an ADR-034 edit.
    /// </para>
    /// </remarks>
    /// <returns>
    /// The person-term descriptors, and whether the human/application-user check could not be read (task 132 — the
    /// response built over it is then not cached; Created By binds nothing for this request, as before).
    /// </returns>
    private async Task<(IReadOnlyList<MembershipDescriptor> Descriptors, bool CreatedByUnreadable)> FilterToPeopleTargetingTermsAsync(
        string entityType,
        Guid systemUserId,
        IReadOnlyList<MembershipDescriptor> discovered,
        CancellationToken ct)
    {
        // The registry's CONTACT-typed columns for this entity — the "Assigned *" person columns. Org-typed entries
        // (law firms) are organizations, not people, and are deliberately not admitted.
        var registry = _options.AccessConferringRoles ?? new AccessConferringRegistry();
        var contactColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (registry.Entities.TryGetValue(entityType, out var columns) && columns is not null)
        {
            foreach (var column in columns)
            {
                if (!string.IsNullOrWhiteSpace(column.Field)
                    && string.Equals(column.IdentityType?.Trim(), "Contact", StringComparison.OrdinalIgnoreCase))
                {
                    contactColumns.Add(column.Field.Trim());
                }
            }
        }

        // Task 032b-1b (owner decision 2026-11-08): the TARGETING-ONLY Contact columns — an invoice's sprk_assignedto1/2.
        // They select records FOR the person their contact represents, exactly like a registry Contact column, and confer
        // NO access: this is the only reader of the list (TargetingOnlyColumnsGuardTests); FilterToAccessConferringRoles
        // above never sees it.
        if (MembershipOptionsDefaults.TargetingOnlyColumns.TryGetValue(entityType, out var targetingOnly))
        {
            contactColumns.UnionWith(targetingOnly);
        }

        var result = new List<MembershipDescriptor>(discovered.Count + 2);
        MembershipDescriptor? creatorPerson = null;
        foreach (var d in discovered)
        {
            if (string.IsNullOrWhiteSpace(d.Field))
            {
                continue;
            }

            var field = d.Field.Trim();

            if (PersonOwnershipColumns.Contains(field)
                && string.Equals(d.IdentityType, "SystemUser", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(d);
                continue;
            }

            if (contactColumns.Contains(field)
                && string.Equals(d.IdentityType, "Contact", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(d);
            }

            if (string.Equals(field, CreatorPersonAttribute, StringComparison.OrdinalIgnoreCase)
                && string.Equals(d.IdentityType, "SystemUser", StringComparison.OrdinalIgnoreCase)
                && Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.IsTrustedForAccess(entityType))
            {
                // Task 147 r1: discovered only where the column exists (the schema scripts put it on the roots and the
                // stamped child tables), so a table without it never names it in the query. Bound under the human rule
                // below, with Created By. #2273: and only on a table the BFF stamps — elsewhere the column may be
                // unsecured, so any Write holder could name anyone as its creator. Never on a provenance-only table
                // (spaarke-ip-module-r1 037b, uac-r2 condition c: an IP right link).
                creatorPerson = d;
            }

            // Anything else — owningteam, owningbusinessunit, team/BU/org/account-typed lookups, maker-authored
            // systemuser lookups, a force-included createdby (re-added below under the human rule) — selects nothing.
        }

        var isApplicationUser = await ApplicationUserCheck
            .IsApplicationUserAsync(_dataverse, systemUserId, _logger, ct)
            .ConfigureAwait(false);

        if (isApplicationUser == false)
        {
            result.Add(new MembershipDescriptor(
                Field: CreatedByAttribute,
                Role: CreatedByRole,
                IdentityType: "SystemUser",
                TargetTable: "systemuser",
                Source: "people-targeting"));

            // Task 147 r1 (owner round 28 item 1): "createdbyperson, else createdby". The two terms are OR-ed: a row the
            // BFF created as the application names the person in sprk_createdbyperson (its createdby is the application,
            // which is never a human caller); a row a person created themselves names them in createdby, and no writer
            // stamps sprk_createdbyperson on such a row (it is field-secured, written only by the BFF's app-only creates).
            if (creatorPerson is not null)
            {
                result.Add(new MembershipDescriptor(
                    Field: CreatorPersonAttribute,
                    Role: CreatedByRole,
                    IdentityType: "SystemUser",
                    TargetTable: "systemuser",
                    Source: "people-targeting"));
            }
        }
        else
        {
            _logger.LogWarning(
                "people_targeting_createdby_skipped: systemUserId={SystemUserId} entity={EntityType} reason={Reason} — "
                + "Created By binds only for a human systemuser (applicationid null); an application user never receives "
                + "the set of everything it created (ADR-034 A3).",
                systemUserId,
                entityType,
                isApplicationUser == true ? "application_user" : "systemuser_unreadable");
        }

        // Stable order (by field) so the emitted FetchXML is deterministic.
        result.Sort((a, b) => string.CompareOrdinal(a.Field, b.Field));
        return (result, isApplicationUser is null);
    }

    // ── Descriptor filtering ───────────────────────────────────────────────
    private static IReadOnlyList<MembershipDescriptor> FilterDescriptors(
        IReadOnlyList<MembershipDescriptor> all,
        MembershipResolveOptions options)
    {
        if (all.Count == 0)
        {
            return Array.Empty<MembershipDescriptor>();
        }

        var roleFilter = ToFilterSet(options.Roles);
        var identityTypeFilter = ToFilterSet(options.IdentityTypes);

        if (roleFilter is null && identityTypeFilter is null)
        {
            return all;
        }

        var filtered = new List<MembershipDescriptor>(all.Count);
        foreach (var d in all)
        {
            if (roleFilter is not null && !roleFilter.Contains(d.Role))
            {
                continue;
            }
            if (identityTypeFilter is not null && !identityTypeFilter.Contains(d.IdentityType))
            {
                continue;
            }
            filtered.Add(d);
        }
        return filtered;
    }

    private static HashSet<string>? ToFilterSet(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                set.Add(v.Trim());
            }
        }
        return set.Count == 0 ? null : set;
    }

    // ── FetchXml construction ──────────────────────────────────────────────
    /// <summary>
    /// Builds the OR-joined FetchXml against <paramref name="entityType"/>.
    /// Each descriptor contributes one OR more conditions depending on its
    /// IdentityType:
    ///   SystemUser     → 1 condition (eq systemUserId)
    ///   Contact        → 1 condition (eq contactId) IF contactId present
    ///   Team           → N conditions (in teamIds[])
    ///   BusinessUnit   → 1 condition (eq businessUnitId) IF present
    ///   Account        → 1 condition (eq accountId) IF present
    ///   Organization   → N conditions (in organizationIds[])
    /// Returns the FetchXml text + a small summary used for logging / empty-detection.
    /// </summary>
    private (string FetchXml, FetchSummary Summary) BuildFetchXml(
        string entityType,
        IReadOnlyList<MembershipDescriptor> descriptors,
        PersonIdentity identity,
        int limit,
        MembershipPageCursor cursor,
        Guid systemUserId)
    {
        // The set of attributes we need to project — entity id + each descriptor's
        // field — so the materialization step can attribute rows to roles.
        var projectAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var sb = new StringBuilder(512);
        // NOTE (r5 2026-07-09 — briefing-completeness fix): NO distinct='true'. Dataverse
        // FetchXml with distinct dedupes on the PROJECTED columns and does NOT return the
        // record id unless the primary key is explicitly projected. This query projects only
        // the descriptor lookup fields (owner/team/BU/…), so many records sharing the same
        // lookup values collapsed into a few "distinct" rows WITH EMPTY IDS, which
        // MaterializeResults then dropped (row.Id == Guid.Empty) → membership resolved to 0
        // even for a user who owns 45 matters. This query has no <link-entity>, so each match
        // is exactly one row (no multiplication), and MaterializeResults already dedupes by id
        // (HashSet). distinct was therefore a no-op for dedup and actively broke id retrieval.
        //
        // PAGING (unified-access-control-r2 task 015 — finding A-10 / spec FR-14).
        // The previous shape was `top='{limit+1}'` PLUS, on continuation, `page='N' count='{limit+1}'`.
        // Three defects, all fixed here by adopting ONE scheme — Dataverse's documented
        // page/count paging with a paging cookie:
        //   (1) MIXING top WITH page/count is malformed FetchXml paging: `top` and the
        //       page/count pair are mutually exclusive. We now emit count/page ONLY,
        //       never `top`.
        //   (2) `top={limit+1}` was used as a has-more SENTINEL, but the sentinel row was
        //       then discarded by MaterializeResults while the next page started at
        //       row limit+2 — so exactly one row was silently dropped at every page
        //       boundary. has-more now comes from the platform's own
        //       EntityCollection.MoreRecords signal, so NO data row is ever consumed to
        //       answer "is there more?".
        //   (3) NO <order> meant Dataverse was free to return an ARBITRARY subset for a
        //       given page — pages could overlap or skip rows entirely, and which rows a
        //       capped query returned was not reproducible. We now order by the entity's
        //       primary id, which is the only guaranteed-unique (total, stable) sort key
        //       on an arbitrary Dataverse entity. Ordering by a NON-unique column (e.g.
        //       createdon) would leave ties free to reorder between pages and re-open the
        //       same defect.
        sb.Append("<fetch count='").Append(limit).Append('\'');
        sb.Append(" page='").Append(cursor.Page).Append('\'');
        if (!string.IsNullOrEmpty(cursor.PagingCookie))
        {
            // The cookie is platform-issued XML; it MUST be escaped to embed it in an
            // attribute value (the SDK's own paging samples do the same).
            sb.Append(" paging-cookie='").Append(EscapeXml(cursor.PagingCookie)).Append('\'');
        }
        sb.Append("><entity name='").Append(EscapeXml(entityType)).Append("'>");

        // No <attribute name='primarykey' /> — Fetch automatically returns the
        // entity id. We project each descriptor's lookup field so we can split
        // rows by role in MaterializeResults.
        foreach (var d in descriptors)
        {
            if (projectAttributes.Add(d.Field))
            {
                sb.Append("<attribute name='").Append(EscapeXml(d.Field)).Append("' />");
            }
        }

        // ── Stable total order (FR-14) — MUST precede <filter> per the FetchXml schema
        // sequence (attribute*, order*, filter*, link-entity*).
        sb.Append("<order attribute='")
          .Append(EscapeXml(PrimaryIdAttribute(entityType)))
          .Append("' descending='false' />");

        // OR-joined filter over (field, identity-value) pairs.
        sb.Append("<filter type='or'>");
        var conditionCount = 0;

        foreach (var d in descriptors)
        {
            switch (d.IdentityType)
            {
                case "SystemUser":
                    conditionCount += AppendCondition(sb, d.Field, identity.SystemUserId);
                    break;

                case "Contact":
                    if (identity.ContactId is { } cid)
                    {
                        conditionCount += AppendCondition(sb, d.Field, cid);
                    }
                    else
                    {
                        // R4 spec FR-11 / AC-11: Contact-typed membership descriptor whose
                        // user has no linked contact (systemuser.sprk_primarycontact, or the contact
                        // bound to the user's oid via contact.sprk_externalobjectid — maintained by
                        // ContactIdentityBinder + the identity-link reconciliation job, task 141).
                        // The descriptor is skipped (fail closed). Emit a
                        // structured `member_skipped` warning so Application Insights can
                        // pivot on it (traces | where message contains "member_skipped").
                        //
                        // Field bindings (per FR-11):
                        //   - MatterId  → entityType (the entity being resolved; sprk_matter in
                        //                 the canonical assignedAttorney case)
                        //   - ContactId → systemUserId (the caller whose Contact cross-ref is
                        //                 missing; ContactId itself is NULL — that IS the
                        //                 trigger — so we emit the SystemUserId for traceability)
                        //   - Role      → descriptor.Role (e.g., "assignedAttorney")
                        //   - Reason    → literal "no_systemuser_mapping"
                        //   - Field     → descriptor.Field (e.g., "sprk_assignedattorney1") —
                        //                 extra diagnostic context, not required by FR-11
                        //
                        // The literal token "member_skipped" stays in the message template so
                        // App Insights field-extraction captures the named columns.
                        _logger.LogWarning(
                            "member_skipped: matter={MatterId} contact={ContactId} role={Role} reason={Reason} field={Field}",
                            entityType,
                            systemUserId,
                            d.Role,
                            "no_systemuser_mapping",
                            d.Field);
                    }
                    break;

                case "Team":
                    foreach (var tid in identity.TeamIds)
                    {
                        conditionCount += AppendCondition(sb, d.Field, tid);
                    }
                    break;

                case "BusinessUnit":
                    if (identity.BusinessUnitId is { } buid)
                    {
                        conditionCount += AppendCondition(sb, d.Field, buid);
                    }
                    break;

                case "Account":
                    if (identity.AccountId is { } aid)
                    {
                        conditionCount += AppendCondition(sb, d.Field, aid);
                    }
                    break;

                case "Organization":
                    foreach (var oid in identity.OrganizationIds)
                    {
                        conditionCount += AppendCondition(sb, d.Field, oid);
                    }
                    break;

                default:
                    // Unknown identity-type — operator misconfigured IncludedIdentityTables.
                    // Skip this descriptor; the discovery service already logged on first build.
                    break;
            }
        }

        sb.Append("</filter></entity></fetch>");

        var summary = new FetchSummary(ConditionCount: conditionCount);
        return (sb.ToString(), summary);
    }

    /// <summary>
    /// The logical name of <paramref name="entityType"/>'s primary-id attribute, used as
    /// the stable total sort key for paging (FR-14). Dataverse names a table's primary key
    /// <c>{entityLogicalName}id</c> — this holds by construction for every <c>sprk_*</c>
    /// custom table (the resolver's actual targets: matter / project / work assignment /
    /// document / event / …) and for the standard tables the membership resolver touches
    /// (<c>account</c>, <c>contact</c>).
    /// <para>
    /// The convention is NOT universal across the whole Dataverse catalogue — a handful of
    /// system tables deviate (e.g. <c>activitypointer</c>'s key is <c>activityid</c>). If the
    /// resolver is ever pointed at such a table, Dataverse REJECTS the query with a 400
    /// ("invalid attribute in order") and <see cref="IDataverseService.RetrieveMultipleAsync(FetchExpression, CancellationToken)"/>
    /// throws — the caller then denies (ADR-003 fail-closed) instead of receiving a partial
    /// set that looks complete. That is the deliberate failure mode: LOUD and safe, not
    /// silent under-grant. Deriving the key from live metadata instead would require
    /// extending <c>IMembershipFieldDiscoveryService</c>/<c>DiscoveryResult</c>, which is
    /// outside this task's file scope — recorded in the task notes as the follow-up.
    /// </para>
    /// </summary>
    internal static string PrimaryIdAttribute(string entityType)
        => entityType.Trim().ToLowerInvariant() + "id";

    private static int AppendCondition(StringBuilder sb, string field, Guid value)
    {
        if (value == Guid.Empty)
        {
            return 0;
        }
        // FetchXml condition: <condition attribute='X' operator='eq' value='Y' />
        // Guid serialized as "D" format (canonical 32 hex digits with hyphens, no braces).
        sb.Append("<condition attribute='")
          .Append(EscapeXml(field))
          .Append("' operator='eq' value='")
          .Append(value.ToString("D", CultureInfo.InvariantCulture))
          .Append("' />");
        return 1;
    }

    private static string EscapeXml(string value)
    {
        // FetchXml uses single-quoted attribute values; escape '<', '>', '&', '\''.
        // Field names + entity logical names are restricted Dataverse identifiers
        // (alphanumeric + underscore), so this is defense-in-depth.
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
    }

    // ── Result materialization ─────────────────────────────────────────────
    /// <summary>
    /// Walks the EntityCollection for ONE page and produces:
    ///   - distinct, ascending-sorted ids[] for this page
    ///   - byRole map: role → list of ids the user has that role on (this page)
    /// <para>
    /// A-10 / FR-14 fix: this method NO LONGER truncates the page and NO LONGER derives
    /// has-more. Both were the off-by-one. Previously it received <c>top = limit + 1</c>
    /// rows, kept <c>limit</c> of them, and reported <c>hasMore = count &gt; limit</c> — the
    /// (limit+1)th row was DISCARDED here while the caller advanced the cursor past it, so
    /// that row was never served by any page. has-more is now the platform's
    /// <see cref="EntityCollection.MoreRecords"/> flag, read by the caller; a page's rows are
    /// ALL kept.
    /// </para>
    /// <para>
    /// A page is never trimmed even if the platform over-returns relative to
    /// <c>count</c>: dropping rows here is precisely the silent under-grant A-10 describes,
    /// and page/count advances by page NUMBER, so a dropped row would never be re-served.
    /// Over-return is instead logged by the caller and de-duplicated across pages.
    /// </para>
    /// </summary>
    private static (IReadOnlyList<Guid> Ids,
                    IReadOnlyDictionary<string, IReadOnlyList<Guid>> ByRole) MaterializeResults(
        EntityCollection entityCollection,
        IReadOnlyList<MembershipDescriptor> descriptors)
    {
        // Initialize byRole with every role as an empty list — empty buckets help
        // clients distinguish "queried, no matches" from "not in the query".
        var byRoleAccum = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var d in descriptors)
        {
            if (!byRoleAccum.ContainsKey(d.Role))
            {
                byRoleAccum[d.Role] = new HashSet<Guid>();
            }
        }

        var allIds = new HashSet<Guid>();

        foreach (var row in entityCollection.Entities)
        {
            if (row.Id == Guid.Empty)
            {
                continue;
            }
            allIds.Add(row.Id);

            // Attribute the row to each role whose descriptor field carries a non-empty
            // EntityReference on this row. Multiple roles per row are valid + expected
            // (e.g., the user is both owner AND assignedAttorney on the same matter).
            foreach (var d in descriptors)
            {
                if (RowMatchesDescriptor(row, d))
                {
                    byRoleAccum[d.Role].Add(row.Id);
                }
            }
        }

        // Sort ids ascending for a deterministic PUBLIC output shape. NOTE: this is a
        // presentation sort over the rows of ONE page — it is deliberately NOT the paging
        // sort key. Page boundaries are decided server-side by the <order> on the primary id
        // under Dataverse's own uniqueidentifier collation, which does NOT match .NET's
        // Guid.CompareTo byte ordering. The code therefore never re-derives a page boundary
        // client-side; it only stabilises the order of ids WITHIN the page it was handed.
        var sortedIds = allIds.OrderBy(g => g).ToList();

        var byRoleFinal = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
        foreach (var (role, set) in byRoleAccum)
        {
            byRoleFinal[role] = set.OrderBy(g => g).ToList();
        }

        return (sortedIds, byRoleFinal);
    }

    /// <summary>
    /// True when the row's <paramref name="descriptor"/>.Field is populated (as
    /// either an <see cref="EntityReference"/> or a <see cref="Guid"/>) and is non-empty.
    /// The row already matched the OR-filter, so we only need to find WHICH descriptor(s)
    /// match — we don't re-compare values to the identity here.
    /// </summary>
    private static bool RowMatchesDescriptor(Entity row, MembershipDescriptor descriptor)
    {
        if (!row.Contains(descriptor.Field))
        {
            return false;
        }
        var value = row[descriptor.Field];
        return value switch
        {
            EntityReference er => er.Id != Guid.Empty,
            Guid g => g != Guid.Empty,
            _ => false
        };
    }

    // ── Empty response helper ──────────────────────────────────────────────
    private static MembershipResponse BuildEmptyResponse(
        string entityType,
        PersonIdentity identity,
        IReadOnlyList<MembershipDescriptor> descriptors,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<Guid>>>? relatedByRole = null)
    {
        var emptyByRole = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
        foreach (var d in descriptors)
        {
            emptyByRole[d.Role] = Array.Empty<Guid>();
        }
        return new MembershipResponse(
            EntityType: entityType,
            PersonIdentity: identity,
            Ids: Array.Empty<Guid>(),
            ByRole: emptyByRole,
            Count: 0,
            CacheExpiresAt: DateTimeOffset.UtcNow.Add(CacheTtl),
            ContinuationToken: null,
            RelatedByRole: relatedByRole);
    }

    // ── R3 Part 1D — transitive expansion (task 054) ───────────────────────
    /// <summary>
    /// Resolves transitive memberships per FR-1D.1 / FR-1D.2 / FR-1D.3. For
    /// each entry in <paramref name="includeRelated"/>:
    ///   1. Discover Lookup fields on the related entity whose Targets[] include
    ///      <paramref name="primaryEntity"/> (1-hop verification per Q3).
    ///   2. If no such Lookups exist → throw <see cref="MembershipDepthExceededException"/>
    ///      with reason "not-a-direct-lookup-target" — the caller's request cannot
    ///      be satisfied within the 1-hop budget.
    ///   3. Build a single FetchXml query against the related entity:
    ///        - Filter type='or' over (lookupField, primaryId) pairs using
    ///          the <c>in</c> operator so all primary ids are joined in one
    ///          condition per lookup field (efficient — single round trip).
    ///        - Project the related entity's id + each back-reference lookup
    ///          field so MaterializeResults can attribute rows to per-lookup
    ///          "roles" (e.g., a document's <c>sprk_matter</c> back-reference).
    ///   4. Materialize: dedupe ids, sort, build per-role buckets keyed by
    ///      derived role name (CamelCase strategy mirrors the primary resolver).
    ///
    /// Empty <paramref name="primaryIds"/> short-circuits the FetchXml — the
    /// 1-hop discovery still runs (so unknown-entity validation surfaces) but
    /// the result is the empty inner map (role keys → empty id lists).
    ///
    /// Throws <see cref="MembershipDepthExceededException"/> for any entry whose
    /// related entity cannot be resolved (unknown-entity) OR has no 1-hop Lookup
    /// back to the primary entity (not-a-direct-lookup-target). The endpoint
    /// layer maps this to 400 BadRequest per the 1-hop binding in FR-1D.2.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<Guid>>>>
        ResolveTransitiveAsync(
            string primaryEntity,
            IReadOnlyList<Guid> primaryIds,
            IReadOnlyList<string> includeRelated,
            CancellationToken ct)
    {
        // Outer dict: related entity → per-role inner map. Ordinal keys
        // (Dataverse logical names are lowercase ASCII) so output is stable
        // across .NET releases.
        var outer = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<Guid>>>(
            StringComparer.Ordinal);

        // De-dup + normalize the requested entries (the endpoint may already
        // do this, but the resolver is the policy enforcement point — defense
        // in depth).
        var requested = new List<string>(includeRelated.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in includeRelated)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }
            var normalized = entry.Trim().ToLowerInvariant();
            if (seen.Add(normalized))
            {
                requested.Add(normalized);
            }
        }

        foreach (var relatedEntity in requested)
        {
            ct.ThrowIfCancellationRequested();

            // ── 1-hop verification via metadata discovery ──────────────────
            IReadOnlyList<string> backRefLookups;
            try
            {
                backRefLookups = await _discovery
                    .DiscoverLookupsTargetingAsync(relatedEntity, primaryEntity, ct)
                    .ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                // Unknown related entity (metadata fetch failed). Surface as a
                // 1-hop-not-possible error so the endpoint returns 400, not 500.
                throw new MembershipDepthExceededException(
                    offendingEntry: relatedEntity,
                    reasonTag: "unknown-entity",
                    message: $"includeRelated entry '{relatedEntity}' could not be resolved: " +
                             $"{ex.Message}",
                    inner: ex);
            }

            if (backRefLookups.Count == 0)
            {
                throw new MembershipDepthExceededException(
                    offendingEntry: relatedEntity,
                    reasonTag: "not-a-direct-lookup-target",
                    message: $"includeRelated entry '{relatedEntity}' has no Lookup field " +
                             $"targeting '{primaryEntity}'. The 1-hop max enforced by " +
                             $"FR-1D.2 requires a direct relationship; transitive expansion " +
                             $"beyond a single hop is not supported.");
            }

            // ── No primary ids → empty inner map but preserve role keys ────
            if (primaryIds.Count == 0)
            {
                var emptyInner = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
                foreach (var field in backRefLookups)
                {
                    emptyInner[DeriveRoleFromField(field)] = Array.Empty<Guid>();
                }
                outer[relatedEntity] = emptyInner;
                continue;
            }

            // ── Build FetchXml: OR-joined `in` conditions per back-ref lookup
            // Strategy: single Fetch projects (id + each back-ref lookup field);
            // filter type='or' contains one <condition operator='in'> per lookup
            // field with all primary ids as <value> children. Materialization
            // mirrors MaterializeResults' descriptor-based row attribution.
            var fetchXml = BuildTransitiveFetchXml(relatedEntity, backRefLookups, primaryIds);
            var fetch = new FetchExpression(fetchXml);
            var entityCollection = await _dataverse
                .RetrieveMultipleAsync(fetch, ct)
                .ConfigureAwait(false);

            var inner = MaterializeTransitiveResults(entityCollection, backRefLookups);
            outer[relatedEntity] = inner;
        }

        return outer;
    }

    /// <summary>
    /// Builds the FetchXml for a single related-entity transitive query.
    /// Projects entity id + each back-ref lookup; filter type='or' contains
    /// one <c>in</c> condition per back-ref lookup with all primary ids as
    /// value children. The <c>in</c> operator handles up to 500 values per
    /// condition in standard Dataverse — primary ids[] is already bounded by
    /// the resolver's effectiveLimit (default 500, max 5000).
    /// </summary>
    private static string BuildTransitiveFetchXml(
        string relatedEntity,
        IReadOnlyList<string> backRefLookups,
        IReadOnlyList<Guid> primaryIds)
    {
        // Cap to MaxLimit defensively — the primary resolver already truncates
        // ids[] to effectiveLimit (<= MaxLimit), but a future caller of this
        // helper might not.
        var capped = primaryIds.Count <= MembershipResolveOptions.MaxLimit
            ? primaryIds
            : primaryIds.Take(MembershipResolveOptions.MaxLimit).ToList();

        var sb = new StringBuilder(512);
        // top is generous — transitive results are 1-hop only and naturally
        // bounded by the related-entity volume. We use the primary MaxLimit
        // as a sane ceiling. NO distinct='true' (see BuildFetchXml note): distinct
        // without projecting the primary key returns empty ids in Dataverse FetchXml;
        // MaterializeTransitiveResults dedupes by id, so distinct is unneeded + harmful.
        sb.Append("<fetch top='").Append(MembershipResolveOptions.MaxLimit).Append('\'');
        sb.Append("><entity name='").Append(EscapeXml(relatedEntity)).Append("'>");

        // Project each back-ref lookup field so MaterializeTransitiveResults
        // can attribute rows to roles.
        foreach (var field in backRefLookups)
        {
            sb.Append("<attribute name='").Append(EscapeXml(field)).Append("' />");
        }

        // Stable total order (FR-14, same defect class as the primary query). This query is
        // single-page (top only, no continuation), so <order> does not affect completeness —
        // but WITHOUT it, `top` selects an ARBITRARY MaxLimit-sized subset when a caller has
        // more related rows than the cap, and re-running the same request can return a
        // different subset. Ordering by the primary id makes "which rows the cap kept"
        // reproducible.
        sb.Append("<order attribute='")
          .Append(EscapeXml(PrimaryIdAttribute(relatedEntity)))
          .Append("' descending='false' />");

        sb.Append("<filter type='or'>");
        foreach (var field in backRefLookups)
        {
            sb.Append("<condition attribute='").Append(EscapeXml(field)).Append("' operator='in'>");
            foreach (var id in capped)
            {
                if (id == Guid.Empty)
                {
                    continue;
                }
                sb.Append("<value>")
                  .Append(id.ToString("D", CultureInfo.InvariantCulture))
                  .Append("</value>");
            }
            sb.Append("</condition>");
        }
        sb.Append("</filter></entity></fetch>");

        return sb.ToString();
    }

    /// <summary>
    /// Materializes a transitive-query EntityCollection into the inner
    /// <c>role → ids</c> map. Mirrors <see cref="MaterializeResults"/> but
    /// scoped to back-reference lookups (no IdentityType branching needed —
    /// every Lookup is treated as one role).
    /// </summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<Guid>> MaterializeTransitiveResults(
        EntityCollection entityCollection,
        IReadOnlyList<string> backRefLookups)
    {
        var byRoleAccum = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var field in backRefLookups)
        {
            byRoleAccum[DeriveRoleFromField(field)] = new HashSet<Guid>();
        }

        foreach (var row in entityCollection.Entities)
        {
            if (row.Id == Guid.Empty)
            {
                continue;
            }
            foreach (var field in backRefLookups)
            {
                if (!row.Contains(field))
                {
                    continue;
                }
                var value = row[field];
                var matches = value switch
                {
                    EntityReference er => er.Id != Guid.Empty,
                    Guid g => g != Guid.Empty,
                    _ => false
                };
                if (matches)
                {
                    byRoleAccum[DeriveRoleFromField(field)].Add(row.Id);
                }
            }
        }

        var inner = new Dictionary<string, IReadOnlyList<Guid>>(StringComparer.Ordinal);
        foreach (var (role, set) in byRoleAccum)
        {
            inner[role] = set.OrderBy(g => g).ToList();
        }
        return inner;
    }

    /// <summary>
    /// Derive a public-facing role name from a back-reference Lookup field
    /// name using the same CamelCase strategy as the primary discovery service
    /// (strip <c>sprk_</c> prefix + strip trailing digits + first char lowercase).
    /// Kept as a local helper rather than calling into
    /// <see cref="MembershipFieldDiscoveryService.DeriveRoleNameCamelCase"/>
    /// directly to keep the transitive code self-contained (avoids reaching
    /// across a sibling internal API).
    /// </summary>
    private static string DeriveRoleFromField(string field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return field ?? string.Empty;
        }

        var trimmed = field.Trim();
        var working = trimmed;

        const string prefix = "sprk_";
        if (working.Length > prefix.Length &&
            working.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            working = working.Substring(prefix.Length);
        }

        // Strip trailing digits.
        var endTrim = working.Length;
        while (endTrim > 0 && char.IsDigit(working[endTrim - 1]))
        {
            endTrim--;
        }
        if (endTrim > 0)
        {
            working = working.Substring(0, endTrim);
        }

        if (working.Length == 0)
        {
            return trimmed;
        }

        var first = char.ToLower(working[0], CultureInfo.InvariantCulture);
        return working.Length == 1
            ? first.ToString(CultureInfo.InvariantCulture)
            : first + working.Substring(1);
    }

    // ── Paging helpers ─────────────────────────────────────────────────────
    private static int ClampLimit(int requested)
    {
        if (requested <= 0)
        {
            return MembershipResolveOptions.DefaultLimit;
        }
        return Math.Min(requested, MembershipResolveOptions.MaxLimit);
    }

    /// <summary>
    /// Decides whether another page exists and, if so, encodes the cursor for it.
    /// <para>
    /// has-more is the platform's <see cref="EntityCollection.MoreRecords"/> flag — the
    /// authoritative signal, and crucially one that costs no data row (the old
    /// <c>top = limit + 1</c> sentinel consumed one). The <c>returned &gt;= pageSize</c>
    /// disjunct is a deliberate belt: a provider that returns a FULL page while reporting
    /// <c>MoreRecords = false</c> would otherwise silently truncate the caller's set — the
    /// exact A-10 failure. The cost of the belt is one extra round trip returning zero rows
    /// when a result set happens to be an exact multiple of the page size; the cost of
    /// omitting it is an undetectable under-grant, so the trade is not close.
    /// </para>
    /// </summary>
    private string? BuildNextContinuationToken(
        EntityCollection collection,
        MembershipPageCursor cursor,
        int pageSize,
        string entityType)
    {
        var returned = collection.Entities.Count;

        if (returned > pageSize)
        {
            // Never trimmed (see MaterializeResults) — surfaced so an over-returning
            // provider is diagnosable rather than silently reshaping the page.
            _logger.LogWarning(
                "MembershipResolverService: page {Page} for entity={EntityType} returned {Returned} rows " +
                "for count={PageSize}. Rows are kept (never trimmed) and de-duplicated across pages.",
                cursor.Page, entityType, returned, pageSize);
        }

        var hasMore = collection.MoreRecords || returned >= pageSize;
        if (!hasMore)
        {
            return null;
        }

        return EncodeContinuation(new MembershipPageCursor(cursor.Page + 1, collection.PagingCookie));
    }

    /// <summary>
    /// One position in the membership result stream: the 1-based FetchXml page number plus
    /// the platform-issued paging cookie for the PREVIOUS page (empty on the first page).
    /// This replaces the old bare skip-count, which could not express Dataverse paging at all.
    /// </summary>
    internal readonly record struct MembershipPageCursor(int Page, string? PagingCookie)
    {
        internal static MembershipPageCursor First => new(1, null);
    }

    /// <summary>Continuation-token format marker. Bumped when the token layout changes.</summary>
    private const string ContinuationTokenVersion = "v2";

    /// <summary>
    /// Encodes a cursor as an opaque base64url continuation token. Callers round-trip the
    /// value via <see cref="MembershipResolveOptions.ContinuationToken"/> and MUST NOT parse it.
    /// </summary>
    private static string EncodeContinuation(MembershipPageCursor cursor)
    {
        // "v2|{page}|{cookie}" — the cookie may itself contain '|', so it is the LAST
        // field and is never split.
        var payload = string.Concat(
            ContinuationTokenVersion,
            "|",
            cursor.Page.ToString(CultureInfo.InvariantCulture),
            "|",
            cursor.PagingCookie ?? string.Empty);

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>
    /// Decodes a previously-emitted continuation token.
    /// <para>
    /// A-10 / FR-14: a malformed token now THROWS <see cref="ArgumentException"/> (surfaced as
    /// 400 by <c>MembershipEndpoints</c>) instead of silently decoding to "skip 0". The old
    /// fail-soft behaviour turned a corrupt or stale cursor into a silent restart at page 1 —
    /// a paging caller would then re-read page 1 forever, or stop early believing it had seen
    /// everything. Neither is acceptable for a set that gates authorization: an unusable
    /// cursor is a caller error and must be reported, never guessed.
    /// </para>
    /// </summary>
    private static MembershipPageCursor DecodeContinuation(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return MembershipPageCursor.First;
        }

        static ArgumentException Invalid(string reason) => new(
            $"continuationToken is not a valid membership continuation token ({reason}). " +
            "Pass the exact value returned in a prior response's continuationToken, or omit it " +
            "to start from the first page.",
            "options");

        string payload;
        try
        {
            var normalized = token.Trim().Replace('-', '+').Replace('_', '/');
            switch (normalized.Length % 4)
            {
                case 1: throw Invalid("bad base64url length");
                case 2: normalized += "=="; break;
                case 3: normalized += "="; break;
            }
            payload = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
        }
        catch (FormatException)
        {
            throw Invalid("not base64url");
        }

        // Split into at most 3 parts so a cookie containing '|' survives intact.
        var parts = payload.Split('|', 3);
        if (parts.Length != 3 || !string.Equals(parts[0], ContinuationTokenVersion, StringComparison.Ordinal))
        {
            throw Invalid("unrecognised token version");
        }
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page < 1)
        {
            throw Invalid("page out of range");
        }

        return new MembershipPageCursor(page, parts[2].Length == 0 ? null : parts[2]);
    }

    // ── Cache helpers ──────────────────────────────────────────────────────
    /// <summary>
    /// Builds the resource-id segment passed to <see cref="ITenantCache"/>.
    /// Tenant ID is supplied separately at the call site (per FR-05); the
    /// returned string carries the user + entity + options-hash composition.
    /// </summary>
    private static string BuildCacheId(Guid systemUserId, string entityType, MembershipResolveOptions options)
        => ComposeCacheId(SystemUserSubject(systemUserId), entityType, HashOptions(options));

    /// <summary>
    /// The ONE composition of a membership cache id: <c>{subject}:{entityType}:{optionsHash}</c>. Readers pass real
    /// values; the eviction patterns of <see cref="IMembershipCacheInvalidator"/> pass the Redis glob <c>*</c> for the
    /// segments they do not fix (task 132), so a pattern cannot drift from the key a read wrote.
    /// </summary>
    internal static string ComposeCacheId(string subject, string entityType, string optionsHash)
        => $"{subject}:{entityType}:{optionsHash}";

    /// <summary>
    /// Whether a membership resolution for <paramref name="normalizedEntity"/> is cached at all — the ONE predicate the
    /// reader (both planes) and the eviction hook (<see cref="IMembershipCacheInvalidator"/>, which builds no
    /// per-entity membership pattern for an uncached type) share. False only for a table Dataverse re-owns as a side
    /// effect of a secure root's Assign cascade (<c>AssignCascadeChildOwners.IsReownedByCascade</c> — task 132
    /// integration residual): those owner changes have no BFF write to evict after, so the answer is always read live.
    /// </summary>
    internal static bool CachesEntityType(string normalizedEntity)
        => !Sprk.Bff.Api.Infrastructure.Dataverse.AssignCascadeChildOwners.IsReownedByCascade(normalizedEntity);

    /// <summary>The subject segment of a systemuser-plane cache id (task 132 — shared with the eviction patterns).</summary>
    internal static string SystemUserSubject(Guid systemUserId) => systemUserId.ToString("D");

    /// <summary>
    /// Builds the resource-id segment for the contact-anchored entry point.
    /// Namespaced with a <c>contact:</c> prefix so contact-keyed entries never
    /// collide with the systemuser-keyed cache (a bare <c>{systemUserId:D}:</c>
    /// prefix). Shares the same options-hash composition as
    /// <see cref="BuildCacheId"/>.
    /// </summary>
    private static string BuildContactCacheId(Guid contactId, string entityType, MembershipResolveOptions options)
        => ComposeCacheId($"contact:{contactId:D}", entityType, HashOptions(options));

    /// <summary>
    /// Options hash — deterministic across equivalent option values regardless of
    /// ordering. Covers EVERY option that changes the resolved row set: Roles,
    /// IdentityTypes, IncludeRelated, Limit, ContinuationToken (so paging requests cache
    /// per-page), <see cref="MembershipResolveOptions.AccessConferringOnly"/> and
    /// <see cref="MembershipResolveOptions.OrganizationIds"/> and (task 152, appended only when set)
    /// <see cref="MembershipResolveOptions.PeopleTargeting"/>. First 8 bytes → 16 hex chars;
    /// collision risk negligible at this scope.
    /// </summary>
    /// <remarks>
    /// 🚨 <b><c>AccessConferringOnly</c> and <c>OrganizationIds</c> were ADDED to this hash by task
    /// 043, and the omission was a latent disclosure — not a tidiness fix.</b>
    /// <para>
    /// Task 041 introduced <c>AccessConferringOnly</c> as the systemuser plane's registry-filter
    /// opt-in but did not add it here, which was harmless only because 041 deliberately left the
    /// flag unset at every call site. Task 043 sets it <c>true</c> in
    /// <c>AccessibleRecordSetService.ComposeForSystemUserAsync</c>. From that moment the
    /// AUTHORIZATION caller (filtered, <c>true</c>) and the SCOPING caller
    /// (<c>Api/Membership/MembershipEndpoints</c>, unfiltered, <c>false</c>) would have shared one
    /// cache entry — same user, same entity, same Limit, therefore the same
    /// <c>{systemUserId}:{entityType}:{optionsHash}</c> — for the cache TTL (5 min then). Whichever call
    /// arrived first would decide what the other saw, and in the direction that matters: a scoping
    /// call landing first hands the authorization gate the UNFILTERED descriptor set, which is
    /// exactly the register A-8 over-inclusion FR-24 exists to close, reintroduced through Redis
    /// rather than through code.
    /// </para>
    /// <para>
    /// <c>OrganizationIds</c> is the same hazard in a new option: two compositions for one contact
    /// differ ONLY by which organizations were bound (task 043 resolves one walk per distinct
    /// standing-grant baseline), so omitting it would serve one baseline's row set as another's.
    /// </para>
    /// <para>
    /// The general rule for this method: an option that can change the returned rows MUST appear
    /// here. A cache key narrower than the query it stores is not a performance detail — on an
    /// authorization path it is a way to answer the wrong question quietly.
    /// </para>
    /// </remarks>
    private static string HashOptions(MembershipResolveOptions options)
    {
        var sb = new StringBuilder(64);
        sb.Append("r:").Append(HashSorted(options.Roles)).Append('|');
        sb.Append("i:").Append(HashSorted(options.IdentityTypes)).Append('|');
        sb.Append("x:").Append(HashSorted(options.IncludeRelated)).Append('|');
        sb.Append("l:").Append(options.Limit).Append('|');
        sb.Append("c:").Append(options.ContinuationToken ?? string.Empty).Append('|');
        sb.Append("a:").Append(options.AccessConferringOnly ? '1' : '0').Append('|');
        sb.Append("o:").Append(HashSortedGuids(options.OrganizationIds));

        // ADR-034 A3 (task 152): the people-targeting surface. Appended ONLY when set, so every pre-existing caller's
        // key is byte-identical (no orphaned entries, no cold cache on deploy) while a people-targeted call and an
        // AI-scoping call for the same user + entity can never share an entry — the task-043 disclosure shape in
        // the opposite direction (an AI-scoping call landing first would hand the briefing every team/BU-owned row).
        if (options.PeopleTargeting)
        {
            sb.Append("|p:1");
        }

        var hashInput = sb.ToString();
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(hashInput));
        return Convert.ToHexString(hashBytes, 0, 8).ToLowerInvariant();
    }

    private static string HashSorted(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return "*";
        }
        var sorted = values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim().ToLowerInvariant())
            .Distinct()
            .OrderBy(v => v, StringComparer.Ordinal);
        return string.Join(",", sorted);
    }

    /// <summary>
    /// The Guid counterpart of <see cref="HashSorted(IReadOnlyList{string}?)"/> — order-independent
    /// and duplicate-independent, so two callers that bind the same organizations in a different
    /// order share a cache entry, and two that bind different ones never do.
    /// </summary>
    private static string HashSortedGuids(IReadOnlyList<Guid>? values)
    {
        if (values is null || values.Count == 0)
        {
            return "*";
        }
        var sorted = values
            .Where(v => v != Guid.Empty)
            .Select(v => v.ToString("D", CultureInfo.InvariantCulture))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal);
        return string.Join(",", sorted);
    }

    private async Task<MembershipResponse?> TryGetFromCacheAsync(string tenantId, string? cacheId, CancellationToken ct)
    {
        if (cacheId is null)
        {
            return null; // an uncached entity type (CachesEntityType) — always resolved live
        }

        try
        {
            return await _cache.GetAsync<MembershipResponse>(
                tenantId,
                CacheResource,
                cacheId,
                CacheVersion,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Cache failure must NOT break resolution — fall through to re-resolve.
            _logger.LogWarning(ex,
                "MembershipResolverService failed to read cache for tenant={TenantId} id={CacheId}; " +
                "falling through to live resolve",
                tenantId, cacheId);
            return null;
        }
    }

    /// <summary>
    /// The systemuser path's ONE cache gate (task 132 · C12): a response built over a faulted read is not stored.
    /// </summary>
    private async Task TrySetCacheUnlessFaultedAsync(
        string tenantId, string? cacheId, MembershipResponse response, bool faulted, Guid systemUserId, CancellationToken ct)
    {
        if (faulted)
        {
            _logger.LogWarning(
                "MembershipResolverService: response for systemUserId={SystemUserId} entity={EntityType} was built over a " +
                "FAULTED identity/people-targeting read; returned to this request only and NOT cached (task 132)",
                systemUserId, response.EntityType);
            return;
        }

        await TrySetCacheAsync(tenantId, cacheId, response, ct).ConfigureAwait(false);
    }

    private async Task TrySetCacheAsync(string tenantId, string? cacheId, MembershipResponse response, CancellationToken ct)
    {
        if (cacheId is null)
        {
            return; // an uncached entity type (CachesEntityType)
        }

        try
        {
            await _cache.SetAsync(
                tenantId,
                CacheResource,
                cacheId,
                CacheVersion,
                response,
                CacheTtl,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "MembershipResolverService failed to write cache for tenant={TenantId} id={CacheId}; " +
                "next call will re-resolve (no functional impact)",
                tenantId, cacheId);
        }
    }

    /// <summary>Small summary used for logging + empty-detection.</summary>
    private readonly record struct FetchSummary(int ConditionCount);
}
