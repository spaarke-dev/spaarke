// R3 Part 1 — User-Record Membership Resolution (discovery implementation)
// Task 030 (2026-06-21): Metadata-driven Lookup-field discovery.
//
//   1. Cache lookup (Redis via IDistributedCache, key "membership:discovery:{entityType}").
//      TTL = MembershipOptions.MetadataCacheTtlMinutes (default 60 min, ADR-009).
//      Cache failures are graceful — fall through to live metadata fetch.
//   2. On cache miss, fetch entity metadata via the existing canonical pattern
//      from Sprk.Bff.Api.Services.Dataverse.MetadataService (RetrieveEntityRequest
//      with EntityFilters.Attributes, routed through DataverseServiceClientImpl
//      .OrganizationService.Execute) — protected virtual seam allows unit-test
//      subclasses to bypass Dataverse without inventing a new interface.
//   3. Classify each Lookup attribute:
//        a. Targets[]-intersects-configured-identity-tables → keep — ONE descriptor
//           per matched identity type, in target order (task 172 / #1011: the
//           polymorphic Owner column yields SystemUser + Team)
//        b. matches GlobalFieldExclusions → ExcludedField (reason="global-exclusion")
//           (unless per-entity IncludedFields force-includes it — reason="override")
//        c. matches per-entity ExcludedFields → ExcludedField (reason="per-entity-exclusion")
//        d. otherwise (target not in identity list) → IgnoredField
//           (reason="target-table-not-in-identity-list", carries Target name)
//   4. Derive role name via CamelCase strategy (strip sprk_ prefix + strip
//      trailing digits + camelCase), OR use FieldRoleOverrides verbatim when
//      configured for that field (Source="override" in that case).
//   5. Derive identity-type by lookup of TargetTable in IncludedIdentityTables.
//   6. Cache the DiscoveryResult + return.
//
// Per Q4 owner clarification (2026-06-20): sprk_assignedlawfirm1/2 target
// sprk_organization (NOT contact). The identity-type for those fields therefore
// resolves to "Organization" — handled correctly by the generic target-table-
// to-identity-type map, no special-casing required.
//
// ADR-013 (placement under Services/Ai/Membership/); ADR-010 (concrete +
// interface as testing seam); ADR-009 (Redis cache 1h TTL configurable).
// bff-extensions.md §A pre-merge checklist applied in
// notes/bff-publish-size-task030.md.
//
// Reference: projects/spaarke-platform-foundations-r3/spec.md FR-1A.1
//            through FR-1A.4, FR-1A.7; design.md Part 1 § "Discovery algorithm".

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
using Sprk.Bff.Api.Services.Communication.Access;

namespace Sprk.Bff.Api.Services.Ai.Membership;

/// <summary>
/// Metadata-driven Lookup-field discovery for the membership-resolution feature
/// (R3 Part 1). Implements <see cref="IMembershipFieldDiscoveryService"/>.
/// Caches per-entity results in Redis with TTL from
/// <see cref="MembershipOptions.MetadataCacheTtlMinutes"/> (default 60 min).
/// </summary>
public class MembershipFieldDiscoveryService : IMembershipFieldDiscoveryService
{
    /// <summary>
    /// Cache resource label (per ITenantCache contract). On-wire key becomes
    /// <c>tenant:{tenantId}:membership-discovery:{entityType}:v{CacheVersion}</c>.
    /// </summary>
    /// <remarks>
    /// Phase 2 invalidation (FR-2P2.8): admin <c>refresh-metadata</c> endpoint
    /// (task 036) wipes all entries by entity. NOTE (NFR-08 SYSTEM-LEVEL exception
    /// candidate, inventory group 017): the underlying field-discovery catalog
    /// is Dataverse-entity-schema metadata — effectively org-wide. Per inventory
    /// recommendation, migrated as tenant-scoped because one BFF == one tenant
    /// (Q5 audit 2026-05-27); within a tenant, the data is org-wide.
    /// </remarks>
    internal const string CacheResource = "membership-discovery";

    /// <summary>Cache schema version per ADR-009.</summary>
    /// <remarks>
    /// <b>Bumped 1 → 2 by unified-access-control-r2 task 172 (GitHub #1011).</b> The cache KEY is
    /// unchanged (tenant + entity type), but the cached VALUE's shape changed: a polymorphic lookup now
    /// yields one descriptor per matched identity type (<c>ownerid</c> → SystemUser AND Team) instead of
    /// one. A v1 entry is still addressable under the same key, so without the bump a pre-deploy
    /// single-descriptor result would be served for up to <see cref="MembershipOptions.MetadataCacheTtlMinutes"/>
    /// (60 min) and team-owned records would keep resolving to nobody. The bump orphans every v1 entry;
    /// they expire on their own TTL.
    /// <para>
    /// <b>Bumped 2 → 3 by GitHub #2152.</b> The key and shape are unchanged, but the exclusion rule is not:
    /// the ADR-034 mandatory audit lookups (<c>createdby</c>, <c>modifiedby</c>, <c>createdonbehalfby</c>,
    /// <c>modifiedonbehalfby</c>) are now always excluded. A v2 entry built where a configured exclusion list
    /// replaced them would still be addressable and would keep serving touch history as membership for up to
    /// the TTL; the bump orphans every v2 entry.
    /// </para>
    /// <para>
    /// <b>Bumped 3 → 4 by GitHub #4482.</b> Three more mandatory exclusions (who published, re-dated or retired a Procedure or a rate card).
    /// Their columns are created before the BFF that excludes them is deployed, so a v3 entry may already list them as membership.
    /// </para>
    /// </remarks>
    internal const int CacheVersion = 4;

    // Strip trailing decimal digits from a logical name suffix, e.g.,
    // "assignedattorney1" → "assignedattorney". Matches the CamelCase strategy
    // documented in design.md Part 1 § Discovery algorithm step 5.
    private static readonly Regex TrailingDigitsRegex = new(
        @"\d+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ── R7 W12 T130 follow-up (2026-06-30) — well-known target sets for
    // polymorphic Owner + Customer attributes. These are fixed by the Dataverse
    // data model regardless of solution / entity — every Owner column targets
    // systemuser + team; every Customer column targets account + contact.
    // Used by FetchLookupAttributesAsync's fallback pass to synthesize
    // LookupAttributeRow entries when the SDK's `.OfType<LookupAttributeMetadata>()`
    // filter drops them (Owner/Customer are separate AttributeTypeCode values
    // but the SDK exposes them without a distinct LookupAttributeMetadata
    // subclass; see FetchLookupAttributesAsync rationale block for evidence).
    // ORDER is load-bearing for determinism only, not for which type binds: since
    // task 172 (#1011) the classifier emits a descriptor for EVERY configured target,
    // in this order (SystemUser first, then Team).
    private static readonly IReadOnlyList<string> OwnerAttributeTargets =
        new[] { "systemuser", "team" };
    private static readonly IReadOnlyList<string> CustomerAttributeTargets =
        new[] { "account", "contact" };

    private readonly IDataverseService _dataverse;
    private readonly ITenantCache _cache;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly MembershipOptions _options;
    private readonly ILogger<MembershipFieldDiscoveryService> _logger;

    // Tracks the set of lowercase-normalized entity-type strings whose cache
    // entries this service has populated since process start. Backs the
    // "refresh-all" code-path in InvalidateCacheAsync (task 036) since neither
    // IDistributedCache (Redis or in-memory) exposes a portable "scan by
    // prefix" API. Used as a Set — value is irrelevant; we choose byte.
    private readonly ConcurrentDictionary<string, byte> _populatedEntityKeys = new(StringComparer.OrdinalIgnoreCase);

    public MembershipFieldDiscoveryService(
        IDataverseService dataverse,
        ITenantCache cache,
        IOptions<MembershipOptions> options,
        ILogger<MembershipFieldDiscoveryService> logger,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _dataverse = dataverse;
        _cache = cache;
        _httpContextAccessor = httpContextAccessor;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the tenant ID for tenant-scoped cache keys (FR-05).
    /// Reads the AAD <c>tid</c> claim from the current HttpContext per ADR-028;
    /// falls back to <c>"anonymous"</c> when no HttpContext is available (e.g.,
    /// admin / background-job invocations of <c>InvalidateCacheAsync</c>).
    /// </summary>
    private string GetTenantId()
        => _httpContextAccessor?.HttpContext?.User?.FindFirst("tid")?.Value
            ?? _httpContextAccessor?.HttpContext?.User?.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value
            ?? "anonymous";

    /// <inheritdoc/>
    public async Task<DiscoveryResult> DiscoverAsync(string entityLogicalName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entityLogicalName))
        {
            throw new ArgumentException(
                "entityLogicalName must not be null, empty, or whitespace.",
                nameof(entityLogicalName));
        }

        ct.ThrowIfCancellationRequested();

        var normalizedName = entityLogicalName.Trim().ToLowerInvariant();
        var tenantId = GetTenantId();

        // ── 1. Cache lookup ────────────────────────────────────────────────
        var cached = await TryGetFromCacheAsync(tenantId, normalizedName, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            _logger.LogDebug(
                "MembershipFieldDiscoveryService cache HIT for entity={EntityType}",
                normalizedName);
            return cached;
        }

        var sw = Stopwatch.StartNew();
        _logger.LogDebug(
            "MembershipFieldDiscoveryService cache MISS for entity={EntityType} — fetching metadata",
            normalizedName);

        // ── 2. Live metadata fetch (virtual seam — unit tests override) ────
        var lookups = await FetchLookupAttributesAsync(normalizedName, ct).ConfigureAwait(false);

        // ── 3-5. Classify, filter, derive role + identity-type ─────────────
        var result = BuildDiscoveryResult(normalizedName, lookups);

        // ── 6. Cache + return ──────────────────────────────────────────────
        await TrySetCacheAsync(tenantId, normalizedName, result, ct).ConfigureAwait(false);

        sw.Stop();
        _logger.LogInformation(
            "MembershipFieldDiscoveryService resolved entity={EntityType} in {ElapsedMs}ms " +
            "(discovered={DiscoveredCount}, excluded={ExcludedCount}, ignored={IgnoredCount})",
            normalizedName,
            sw.ElapsedMilliseconds,
            result.DiscoveredFields.Count,
            result.ExcludedFields.Count,
            result.IgnoredFields.Count);

        return result;
    }

    // ── Classification + role-derivation core ──────────────────────────────
    internal DiscoveryResult BuildDiscoveryResult(
        string normalizedEntityName,
        IReadOnlyList<LookupAttributeRow> lookups)
    {
        // Pre-compute identity-table → identity-type lookup for O(1) per-field
        // resolution. Configured identity-table names compared case-insensitively
        // (Dataverse logical names are canonically lowercase, but operator config
        // may use any casing).
        var identityTypeByTable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cfg in _options.IncludedIdentityTables ?? Enumerable.Empty<IdentityTableConfig>())
        {
            if (string.IsNullOrWhiteSpace(cfg?.Table) || string.IsNullOrWhiteSpace(cfg.IdentityType))
            {
                continue;
            }
            identityTypeByTable[cfg.Table.Trim()] = cfg.IdentityType.Trim();
        }

        var entityOverride = ResolveEntityOverride(normalizedEntityName);
        var exclusionRules = BuildFieldExclusionRules(entityOverride);

        var fieldRoleOverrides = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var kv in entityOverride?.FieldRoleOverrides ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
            {
                continue;
            }
            fieldRoleOverrides[kv.Key.Trim()] = kv.Value.Trim();
        }

        var discoveredFields = new List<MembershipDescriptor>();
        var excludedFields = new List<IgnoredField>();
        var ignoredFields = new List<IgnoredField>();

        foreach (var lookup in lookups)
        {
            if (string.IsNullOrWhiteSpace(lookup.LogicalName))
            {
                continue;
            }

            var field = lookup.LogicalName.Trim();

            var exclusionReason = exclusionRules.ExclusionReason(field);
            if (exclusionReason is not null)
            {
                excludedFields.Add(new IgnoredField(field, exclusionReason));
                continue;
            }

            var isForceIncluded = exclusionRules.IsForceIncluded(field);

            // Collect EVERY target that matches a configured identity table, in the
            // target array's order, one per identity type (unified-access-control-r2
            // task 172, GitHub #1011). Most lookups have exactly one target and are
            // unaffected. A POLYMORPHIC lookup binds every identity type its targets
            // admit — above all the Owner column, whose synthetic targets are
            // { systemuser, team } (OwnerAttributeTargets): it becomes a SystemUser
            // descriptor AND a Team descriptor for the same field and role, so a
            // TEAM-owned row (ownerid = the team's id) resolves to that team's
            // members. Before this, the scan stopped at the first hit, `ownerid`
            // was always SystemUser-only, and a team-owned record resolved to
            // nobody through its Owner column — while team ownership is the product
            // convention (owner decision D-11, 2026-09-22).
            // Consumers that need ONE descriptor per field (the people-targeting
            // surface, the reconciliation job) select or de-duplicate explicitly.
            var matches = new List<(string Target, string IdentityType)>(1);
            foreach (var target in lookup.Targets ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }
                if (identityTypeByTable.TryGetValue(target.Trim(), out var idType)
                    && !matches.Any(m => string.Equals(m.IdentityType, idType, StringComparison.OrdinalIgnoreCase)))
                {
                    matches.Add((target.Trim(), idType));
                }
            }

            if (matches.Count == 0)
            {
                // Capture the first concrete target (if any) for operator visibility.
                var visibleTarget = (lookup.Targets ?? Array.Empty<string>())
                    .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
                    ?.Trim();
                ignoredFields.Add(new IgnoredField(
                    field,
                    "target-table-not-in-identity-list",
                    visibleTarget));
                continue;
            }

            // Derive role name. Override wins over auto-derivation; provenance
            // is "override" when EITHER a role-name override applied OR the
            // field was force-included via IncludedFields (i.e., it would have
            // been globally excluded but the per-entity override resurrected it).
            string role;
            string source;
            if (fieldRoleOverrides.TryGetValue(field, out var roleOverride))
            {
                role = roleOverride;
                source = "override";
            }
            else
            {
                role = DeriveRoleNameCamelCase(field);
                source = isForceIncluded ? "override" : "auto";
            }

            foreach (var (matchedTarget, matchedIdentityType) in matches)
            {
                discoveredFields.Add(new MembershipDescriptor(
                    Field: field,
                    Role: role,
                    IdentityType: matchedIdentityType,
                    TargetTable: matchedTarget,
                    Source: source));
            }
        }

        // Stable ordering for deterministic admin-endpoint output and FetchXml
        // (FR-14). By field ascending — matches the design.md report-endpoint
        // example shape. OrderBy is a STABLE sort, so the descriptors of one
        // polymorphic field keep the target array's order (ownerid: SystemUser,
        // then Team); List.Sort is unstable and could reorder them run to run.
        discoveredFields = discoveredFields
            .OrderBy(d => d.Field, StringComparer.Ordinal)
            .ToList();
        excludedFields.Sort((a, b) => string.CompareOrdinal(a.Field, b.Field));
        ignoredFields.Sort((a, b) => string.CompareOrdinal(a.Field, b.Field));

        return new DiscoveryResult(
            EntityType: normalizedEntityName,
            DiscoveredAt: DateTimeOffset.UtcNow,
            DiscoveredFields: discoveredFields,
            ExcludedFields: excludedFields,
            IgnoredFields: ignoredFields);
    }

    private EntityOverride? ResolveEntityOverride(string normalizedEntityName)
        => _options.EntityOverrides is { } overrides &&
           overrides.TryGetValue(normalizedEntityName, out var matchedOverride)
            ? matchedOverride
            : null;

    /// <summary>
    /// The ONE field-exclusion rule for lookups on an entity, shared by <see cref="BuildDiscoveryResult"/> and
    /// <see cref="DiscoverLookupsTargetingAsync"/> (GitHub #2152): the configured global exclusions — which
    /// <see cref="MembershipOptionsDefaults"/> always unions with the ADR-034 mandatory audit lookups — plus the
    /// entity's own <see cref="EntityOverride.ExcludedFields"/> and <see cref="EntityOverride.IncludedFields"/>.
    /// Names compare trimmed and case-insensitively.
    /// </summary>
    private FieldExclusionRules BuildFieldExclusionRules(EntityOverride? entityOverride)
        => new(
            global: TrimmedNameSet(_options.GlobalFieldExclusions),
            perEntityExclusions: TrimmedNameSet(entityOverride?.ExcludedFields),
            perEntityIncludes: TrimmedNameSet(entityOverride?.IncludedFields));

    private static HashSet<string> TrimmedNameSet(IEnumerable<string>? names)
        => new(
            (names ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim()),
            StringComparer.OrdinalIgnoreCase);

    private sealed class FieldExclusionRules
    {
        private readonly HashSet<string> _global;
        private readonly HashSet<string> _perEntityExclusions;
        private readonly HashSet<string> _perEntityIncludes;

        public FieldExclusionRules(
            HashSet<string> global,
            HashSet<string> perEntityExclusions,
            HashSet<string> perEntityIncludes)
        {
            _global = global;
            _perEntityExclusions = perEntityExclusions;
            _perEntityIncludes = perEntityIncludes;
        }

        public bool IsForceIncluded(string field) => _perEntityIncludes.Contains(field);

        /// <summary>The exclusion reason for <paramref name="field"/>, or null when the field is admitted.</summary>
        public string? ExclusionReason(string field)
        {
            // Per-entity exclusion is unconditional — takes precedence even
            // over per-entity IncludedFields force-include (operators who set
            // both have a configuration conflict; the safer interpretation is
            // "I really do not want this field").
            if (_perEntityExclusions.Contains(field))
            {
                return "per-entity-exclusion";
            }

            return _global.Contains(field) && !_perEntityIncludes.Contains(field)
                ? "global-exclusion"
                : null;
        }
    }

    /// <summary>
    /// CamelCase role-name strategy per design.md Part 1 § Discovery algorithm
    /// step 5: strip <c>sprk_</c> prefix (case-insensitive), strip trailing
    /// numeric digits (e.g., <c>1</c> from <c>assignedattorney1</c>), convert
    /// to camelCase (first character lowercased). Empty/numeric-only/sprk-only
    /// inputs fall through to the trimmed original so callers always see a
    /// non-empty role name.
    /// </summary>
    internal static string DeriveRoleNameCamelCase(string field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return field ?? string.Empty;
        }

        var trimmed = field.Trim();
        var working = trimmed;

        // Strip case-insensitive sprk_ prefix
        const string prefix = "sprk_";
        if (working.Length > prefix.Length &&
            working.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            working = working.Substring(prefix.Length);
        }

        // Strip trailing digits (e.g., "assignedattorney1" → "assignedattorney")
        var stripped = TrailingDigitsRegex.Replace(working, string.Empty);

        // If stripping digits left an empty string (e.g., field was "sprk_1"),
        // fall back to the pre-strip working value so we never emit "".
        if (stripped.Length == 0)
        {
            stripped = working;
        }

        if (stripped.Length == 0)
        {
            return trimmed;
        }

        // CamelCase: first character lowercased; rest of string preserved as-is.
        // Dataverse logical names are canonically lowercase, so this almost
        // always produces "assignedattorney" not "assignedAttorney" — but if
        // a SchemaName-style "AssignedAttorney" sneaks in we still emit
        // "assignedAttorney" correctly.
        var first = char.ToLower(stripped[0], CultureInfo.InvariantCulture);
        return stripped.Length == 1
            ? first.ToString(CultureInfo.InvariantCulture)
            : first + stripped.Substring(1);
    }

    // ── Metadata fetch (virtual seam for tests) ────────────────────────────
    /// <summary>
    /// Fetches the entity's Lookup attributes via Dataverse SDK. Protected
    /// virtual so unit-test subclasses can return canned data without standing
    /// up a ServiceClient mock. Production path mirrors the canonical pattern
    /// used by <c>Services.Dataverse.MetadataService</c>:
    /// <c>RetrieveEntityRequest</c> with <c>EntityFilters.Attributes</c>,
    /// routed through <c>DataverseServiceClientImpl.OrganizationService.Execute</c>.
    /// </summary>
    protected virtual async Task<IReadOnlyList<LookupAttributeRow>> FetchLookupAttributesAsync(
        string entityLogicalName,
        CancellationToken ct)
    {
        var serviceClient = _dataverse.UnwrapServiceClient(nameof(MembershipFieldDiscoveryService));

        var request = new RetrieveEntityRequest
        {
            LogicalName = entityLogicalName,
            EntityFilters = EntityFilters.Attributes,
            RetrieveAsIfPublished = true
        };

        try
        {
            // ServiceClient.Execute is synchronous; wrap with the cancellation
            // token. Matches MetadataService.FetchEntityMetadataAsync precedent.
            var response = (RetrieveEntityResponse)await Task.Run(
                () => serviceClient.Execute(request), ct).ConfigureAwait(false);

            var attributes = response.EntityMetadata?.Attributes ?? Array.Empty<AttributeMetadata>();
            return ProjectLookupAttributeRows(attributes);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex.Message.Contains("Could not find", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(ex,
                "MembershipFieldDiscoveryService: entity '{EntityLogicalName}' not found in Dataverse metadata",
                entityLogicalName);
            throw new InvalidOperationException(
                $"Entity '{entityLogicalName}' not found in Dataverse metadata.", ex);
        }
    }

    // ── R7 W12 T130 follow-up (2026-06-30) — testable projection of the
    // SDK's raw attribute list into LookupAttributeRow[] with polymorphic
    // Owner + Customer synthesis. Extracted from FetchLookupAttributesAsync
    // as `internal static` so unit tests can pin the classification
    // contract without constructing a RetrieveEntityResponse.
    //
    // Rationale + evidence (root cause of production symptom "sprk_matter
    // resolved rows=0 for a user who owns 44 matters via ownerid"):
    //
    //   Empirical check on the shipped Microsoft.Xrm.Sdk.dll
    //   (Microsoft.PowerPlatform.Dataverse.Client v1.1.32 → net6.0 asset)
    //   confirms:
    //     * `LookupAttributeMetadata` is `sealed` and inherits directly from
    //       `AttributeMetadata` — there is no `OwnerAttributeMetadata` subclass
    //       in the modern SDK's public type surface (verified by enumerating
    //       every `*AttributeMetadata` type in the loaded assembly).
    //     * `AttributeMetadata`'s [KnownType] deserialization allow-list does
    //       NOT include a distinct OwnerAttributeMetadata type either — so
    //       Owner-typed attributes deserialize as base `AttributeMetadata`
    //       when the server sends `@odata.type=OwnerAttributeMetadata`.
    //     * `AttributeTypeCode` has three lookup-shaped values —
    //       `Lookup = 6`, `Customer = 1`, `Owner = 9`.
    //
    //   Observed production symptom (R7 W12, 2026-06-30 App Insights):
    //   `MembershipFieldDiscoveryService resolved entity=sprk_matter
    //    (discovered=14, excluded=4, ignored=6)` and
    //   `MembershipResolverService resolved ... (descriptors=14, conditions=9,
    //    rows=0)` — but the user OWNS 44 matters via `ownerid = {systemUserId}
    //    AND statecode = 0` (verified via raw SQL). Only `ownerid` matches
    //    those 44 rows for that user; the assigned* fields do not. Therefore
    //    `ownerid` must be missing from the 14 descriptors — meaning the
    //    `OfType<LookupAttributeMetadata>()` filter dropped it.
    //
    // Fix: after the primary LookupAttributeMetadata pass, walk every
    // attribute whose `AttributeType` is Owner or Customer and synthesize a
    // LookupAttributeRow using the well-known Dataverse target sets
    // (Owner → {systemuser, team}; Customer → {account, contact}). The `seen`
    // set guarantees an attribute captured by the primary path is never
    // double-counted (belt-and-suspenders for SDK versions where the primary
    // path DOES pick up the Owner/Customer attributes).
    internal static IReadOnlyList<LookupAttributeRow> ProjectLookupAttributeRows(
        IEnumerable<AttributeMetadata> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);

        var rows = new List<LookupAttributeRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Primary pass: LookupAttributeMetadata (sealed; covers standard Lookup
        // attributes and — depending on SDK version — some Customer/Owner
        // deserializations). Extract Targets[] as-is.
        foreach (var attr in attributes.OfType<LookupAttributeMetadata>())
        {
            if (string.IsNullOrWhiteSpace(attr.LogicalName))
            {
                continue;
            }

            rows.Add(new LookupAttributeRow(
                LogicalName: attr.LogicalName,
                Targets: attr.Targets ?? Array.Empty<string>()));
            seen.Add(attr.LogicalName);
        }

        // Fallback pass: any Owner or Customer attribute the primary pass
        // didn't catch. Synthesize the well-known target set.
        foreach (var attr in attributes)
        {
            if (attr is null || string.IsNullOrWhiteSpace(attr.LogicalName))
            {
                continue;
            }
            if (seen.Contains(attr.LogicalName))
            {
                continue;
            }

            var syntheticTargets = attr.AttributeType switch
            {
                AttributeTypeCode.Owner => OwnerAttributeTargets,
                AttributeTypeCode.Customer => CustomerAttributeTargets,
                _ => null
            };

            if (syntheticTargets is null)
            {
                continue;
            }

            rows.Add(new LookupAttributeRow(
                LogicalName: attr.LogicalName,
                Targets: syntheticTargets));
            seen.Add(attr.LogicalName);
        }

        return rows;
    }

    // ── Cache helpers ──────────────────────────────────────────────────────
    private async Task<DiscoveryResult?> TryGetFromCacheAsync(
        string tenantId,
        string entityType,
        CancellationToken ct)
    {
        try
        {
            return await _cache.GetAsync<DiscoveryResult>(
                tenantId,
                CacheResource,
                entityType,
                CacheVersion,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Cache failure must NOT break discovery — fall through to live fetch.
            _logger.LogWarning(ex,
                "MembershipFieldDiscoveryService failed to read cache for tenant={TenantId} entity={EntityType}; " +
                "falling through to live metadata fetch",
                tenantId, entityType);
            return null;
        }
    }

    private async Task TrySetCacheAsync(
        string tenantId,
        string entityType,
        DiscoveryResult result,
        CancellationToken ct)
    {
        try
        {
            var ttlMinutes = _options.MetadataCacheTtlMinutes > 0
                ? _options.MetadataCacheTtlMinutes
                : 60;
            await _cache.SetAsync(
                tenantId,
                CacheResource,
                entityType,
                CacheVersion,
                result,
                TimeSpan.FromMinutes(ttlMinutes),
                ct: ct).ConfigureAwait(false);

            // Track the lowercase-normalized entity-type so InvalidateCacheAsync(null, ...)
            // can enumerate populated entries (ITenantCache exposes no portable scan-by-prefix API).
            // Cache write succeeded — recording on success preserves the invariant that the
            // tracking set never references keys that don't exist.
            if (!string.IsNullOrWhiteSpace(entityType))
            {
                _populatedEntityKeys.TryAdd(entityType, 0);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "MembershipFieldDiscoveryService failed to write cache for tenant={TenantId} entity={EntityType}; " +
                "next call will re-resolve (no functional impact)",
                tenantId, entityType);
        }
    }

    // ── Admin cache invalidation (task 036) ────────────────────────────────
    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> InvalidateCacheAsync(
        string? entityLogicalName,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var tenantId = GetTenantId();

        // Single-entity path: targeted invalidation. We invalidate regardless of
        // whether the entity is in the tracked set — the operator may know about a
        // cache entry the service never populated (e.g., set by an older process
        // instance that wrote to the same Redis instance). Returning the requested
        // entity-type lets the admin response show what was acted on.
        if (!string.IsNullOrWhiteSpace(entityLogicalName))
        {
            var normalized = entityLogicalName.Trim().ToLowerInvariant();

            try
            {
                await _cache.RemoveAsync(tenantId, CacheResource, normalized, CacheVersion, ct: ct)
                    .ConfigureAwait(false);
                _populatedEntityKeys.TryRemove(normalized, out _);
                _logger.LogInformation(
                    "MembershipFieldDiscoveryService invalidated cache for entity={EntityType}",
                    normalized);
                return new[] { normalized };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "MembershipFieldDiscoveryService failed to invalidate cache for entity={EntityType}; " +
                    "next call will re-resolve (no functional impact)",
                    normalized);
                // Still report the entity as "refreshed" — the next DiscoverAsync()
                // for it will go to live metadata regardless of whether the explicit
                // RemoveAsync succeeded (worst case: a stale entry expires per TTL).
                return new[] { normalized };
            }
        }

        // Refresh-all path: enumerate everything this service has populated since
        // process start. Snapshot the keys first to avoid mutation during enumeration.
        var keysToInvalidate = _populatedEntityKeys.Keys.ToArray();
        if (keysToInvalidate.Length == 0)
        {
            _logger.LogInformation(
                "MembershipFieldDiscoveryService refresh-all invoked but no discovery cache entries are tracked (cold process or already invalidated)");
            return Array.Empty<string>();
        }

        var invalidated = new List<string>(keysToInvalidate.Length);
        foreach (var entityType in keysToInvalidate)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await _cache.RemoveAsync(tenantId, CacheResource, entityType, CacheVersion, ct: ct)
                    .ConfigureAwait(false);
                _populatedEntityKeys.TryRemove(entityType, out _);
                invalidated.Add(entityType);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "MembershipFieldDiscoveryService failed to invalidate cache for entity={EntityType} during refresh-all; " +
                    "continuing with remaining entries",
                    entityType);
                // Still include it in the invalidated list — see single-entity rationale.
                invalidated.Add(entityType);
            }
        }

        _logger.LogInformation(
            "MembershipFieldDiscoveryService refresh-all invalidated {Count} cache entr(ies)",
            invalidated.Count);
        return invalidated;
    }

    // ── R3 Part 1D — transitive Lookup discovery (task 054) ─────────────────
    /// <inheritdoc/>
    /// <remarks>
    /// On <c>sprk_communication</c> the private-context reference columns (<see cref="PrivateContextColumns.All"/>,
    /// field-mapping-server-write-path-r1 task 056) are never returned, whatever they target. A private message names the core
    /// record it is about there; the reference decides where the message is shown to its two participants, never who reads it,
    /// so it is not a relationship a record-scoped read may follow. Every caller that turns these lookups into a read (the
    /// <c>includeRelated</c> expansion of <see cref="MembershipResolverService"/>) gets only the filing lookups.
    /// </remarks>
    public async Task<IReadOnlyList<string>> DiscoverLookupsTargetingAsync(
        string sourceEntity,
        string targetEntity,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceEntity))
        {
            throw new ArgumentException(
                "sourceEntity must not be null, empty, or whitespace.",
                nameof(sourceEntity));
        }
        if (string.IsNullOrWhiteSpace(targetEntity))
        {
            throw new ArgumentException(
                "targetEntity must not be null, empty, or whitespace.",
                nameof(targetEntity));
        }

        ct.ThrowIfCancellationRequested();

        var normalizedSource = sourceEntity.Trim().ToLowerInvariant();
        var normalizedTarget = targetEntity.Trim().ToLowerInvariant();

        // Re-use the metadata-fetch seam. Per-call cost is one metadata fetch
        // for sourceEntity; production Dataverse cache (60-min TTL within the
        // SDK ServiceClient) keeps repeated calls inexpensive. We intentionally
        // do NOT add a dedicated Redis cache for this method — the existing
        // discovery cache covers same-entity calls; transitive callers run
        // immediately after the primary DiscoverAsync() so the metadata for
        // sourceEntity is typically already warmed in the SDK layer.
        var lookups = await FetchLookupAttributesAsync(normalizedSource, ct)
            .ConfigureAwait(false);

        var excludesPrivateContext = string.Equals(normalizedSource, "sprk_communication", StringComparison.Ordinal);
        // GitHub #2152 (ADR-034 MUST): a back-reference is a membership link too, so the
        // same exclusion rule as DiscoverAsync applies — the four audit lookups
        // (createdby/modifiedby/…onbehalfby) are touch history, never association, and
        // sourceEntity's own EntityOverride governs its own lookups exactly as it does
        // when sourceEntity is discovered directly.
        var exclusionRules = BuildFieldExclusionRules(ResolveEntityOverride(normalizedSource));

        var matches = new List<string>();
        foreach (var lookup in lookups)
        {
            if (string.IsNullOrWhiteSpace(lookup.LogicalName))
            {
                continue;
            }
            if (exclusionRules.ExclusionReason(lookup.LogicalName.Trim()) is not null)
            {
                continue;
            }
            if (lookup.Targets is null || lookup.Targets.Count == 0)
            {
                continue;
            }
            if (excludesPrivateContext
                && PrivateContextColumns.All.Contains(lookup.LogicalName.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            foreach (var target in lookup.Targets)
            {
                if (string.IsNullOrWhiteSpace(target))
                {
                    continue;
                }
                if (string.Equals(target.Trim(), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(lookup.LogicalName.Trim().ToLowerInvariant());
                    break;
                }
            }
        }

        // Stable ordering — deterministic FetchXml emitted by callers.
        matches.Sort(StringComparer.Ordinal);
        return matches;
    }

    /// <summary>
    /// Internal projection of a Dataverse <see cref="LookupAttributeMetadata"/>
    /// down to just the fields the discovery algorithm needs. Decoupling from
    /// the SDK type makes unit-test subclasses much easier — they can build
    /// <see cref="LookupAttributeRow"/> instances directly without constructing
    /// (sealed/internal-init) SDK metadata objects.
    /// </summary>
    /// <param name="LogicalName">Dataverse logical attribute name (lowercase).</param>
    /// <param name="Targets">
    /// The lookup's target entity logical names. May be empty for system /
    /// virtual lookups; the classifier treats empty Targets as
    /// "target-table-not-in-identity-list".
    /// </param>
    protected internal sealed record LookupAttributeRow(
        string LogicalName,
        IReadOnlyList<string> Targets);
}
