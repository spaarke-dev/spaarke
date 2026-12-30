using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Azure.Core;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Infrastructure.Cache;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// Resolves the Tier-1 <b>module entitlement</b> set for a collaboration caller — the list of module
/// codes the client (<c>/me.entitlements</c>) gates tab visibility on (spec FR-07/FR-08/FR-09, owner
/// Option B; project task 072). This is orthogonal to the Tier-2 RECORD scope on
/// <see cref="CallerPrincipal"/> (which records the caller may see): Tier-1 = "which module tabs",
/// Tier-2 = "which records within a module" (<see cref="ExternalModuleRegistry"/>).
///
/// <para><b>Default modules by principal kind</b> (ADR-028 Amendment A8; owner 2026-10-09 option (b) and the
/// 2026-10-10 partner switch; external-access-platform-r3 task 011, spec FR-19 / FR-06). The kind is the
/// SERVER-resolved <see cref="CallerPrincipal.Plane"/> (validated <c>iss</c>/<c>tid</c> only), never client input.
/// Resolved WITHOUT ever fabricating a Contact for an internal user:</para>
/// <list type="bullet">
///   <item><b>Workforce</b> (a <c>systemuser</c> or a workforce contact): the default set
///   <see cref="WorkforceDefaultEntitlements"/> (<c>legal-front-door</c> + <c>policy-library</c>), plus any
///   EXTRAS the caller's Entra <b>App-Role</b> claims (<c>roles</c>) map to through the active
///   <c>sprk_approlemodulemap</c> rows (<c>sprk_approlename</c> → <c>sprk_modulecode</c>). The map is never
///   required for the defaults; adding a role→module mapping is a single data row (FR-08). A workforce CONTACT that can
///   read at least one record also gets <c>assigned-work</c> (the record tabs); that code is never a map extra on this
///   plane (<see cref="IsGrantedWorkforceContact"/>, R4 task 040, FR-24).</item>
///   <item><b>CIAM (external partner)</b>: the outside-counsel set (<see cref="OutsideCounselEntitlements"/>,
///   <c>assigned-work</c>), plus <c>legal-front-door</c> when
///   <see cref="ExternalAccessOptions.PartnerServiceRequestsEnabled"/> is on (default off). There is no
///   per-Contact external entitlement table; record VISIBILITY is governed purely by Tier-2.</item>
/// </list>
///
/// <para>NFR-06: this is UX-honest entitlement DATA only — it never over-reports, and it is not the
/// security boundary (server-side Tier-1 here + Tier-2 record scope are). ADR-009: the small, global
/// App-Role→module map is cached (Redis, 60s TTL) as DATA, never an authorization decision. ADR-010:
/// registered as a concrete typed <see cref="HttpClient"/> (no interface) — a single implementation,
/// mirroring <see cref="ExternalParticipationService"/>. Broker-only (NFR-02): app-only Dataverse read,
/// no OBO, no Graph SDK / AI-internal types.</para>
/// </summary>
public class ModuleEntitlementResolver
{
    /// <summary>
    /// The outside-counsel blanket entitlement set (Option B): every CIAM external contact is entitled
    /// to the outside-counsel module family. <c>assigned-work</c> is the code the external SPA gates the five
    /// record tabs (Projects/Matters/Work Assignments/Documents/Invoices) on, for a CIAM partner and for a granted
    /// workforce contact (<see cref="IsGrantedWorkforceContact"/>); record visibility is Tier-2 either way.
    /// </summary>
    private static readonly IReadOnlyList<string> OutsideCounselModules = new[] { AssignedWorkModule };

    /// <summary>
    /// The CIAM set when the partner service-request switch is on (FR-06/FR-19): the outside-counsel set plus
    /// <c>legal-front-door</c>. Never <c>policy-library</c> — A8 gives partners only the Front Door.
    /// </summary>
    private static readonly IReadOnlyList<string> PartnerServiceRequestModules = new[] { AssignedWorkModule, LegalFrontDoorModule };

    /// <summary>
    /// The workforce default set (A8): every workforce caller — <c>systemuser</c> or workforce contact — gets these
    /// with no <c>sprk_approlemodulemap</c> row. The map only adds extras on top.
    /// </summary>
    private static readonly IReadOnlyList<string> WorkforceDefaultModules = new[] { "legal-front-door", "policy-library" };

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    // ITenantCache resource key. Cached value is the small, GLOBAL App-Role→module config map (DATA per
    // ADR-009), not an authorization decision. Keyed per tenant by ITenantCache; a single logical id.
    private const string MapResource = "approle-module-map";
    private const string MapCacheId = "all";
    private const int CacheVersion = 1;

    private readonly HttpClient _httpClient;
    private readonly ITenantCache _cache;
    private readonly IConfiguration _configuration;
    private readonly TokenCredential _credential;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ExternalAccessOptions _options;
    private readonly ILogger<ModuleEntitlementResolver> _logger;
    private readonly SemaphoreSlim _tokenSemaphore = new(1, 1);
    private AccessToken? _currentToken;

    public ModuleEntitlementResolver(
        HttpClient httpClient,
        ITenantCache cache,
        IConfiguration configuration,
        TokenCredential credential,
        IHttpContextAccessor httpContextAccessor,
        IOptions<ExternalAccessOptions> options,
        ILogger<ModuleEntitlementResolver> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _httpClient = httpClient;
        _cache = cache;
        _configuration = configuration;
        _credential = credential;
        _httpContextAccessor = httpContextAccessor;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>The outside-counsel blanket entitlement set surfaced for the endpoint + tests.</summary>
    public static IReadOnlyList<string> OutsideCounselEntitlements => OutsideCounselModules;

    /// <summary>The workforce default entitlement set (A8) surfaced for tests.</summary>
    public static IReadOnlyList<string> WorkforceDefaultEntitlements => WorkforceDefaultModules;

    /// <summary>The Legal Front Door module code: the four intake wizards and their submit route (r3 task 035, FR-05).</summary>
    public const string LegalFrontDoorModule = "legal-front-door";

    /// <summary>
    /// The record-tab module code: the Projects, Matters, Work Assignments, Documents and Invoices tabs. Blanket for a
    /// CIAM partner (<see cref="OutsideCounselEntitlements"/>); on the workforce plane it is decided ONLY by
    /// <see cref="IsGrantedWorkforceContact"/> (spaarke-SPA-external-access-platform-r4 task 040, FR-24 / #2508).
    /// </summary>
    public const string AssignedWorkModule = "assigned-work";

    /// <summary>
    /// Whether <paramref name="principal"/> is a workforce-plane CONTACT (no systemuser; a WorkforceHome sign-in is the
    /// usual case) whose server-composed accessible set holds at least one record it may READ: a project, a matter or a
    /// work assignment (R4 task 040, FR-24 / #2508; owner 2026-11-09: a contact with no grants sees none of the record
    /// tabs). The set is the one the caller-principal filter already composed for this request
    /// (<c>WorkforcePrincipalStrategy.ComposeAsync</c>): no extra read. Every list behind those tabs stays Tier-2-scoped
    /// by the same set, so this decides only whether the tabs are offered, never which records they list. A licensed
    /// <c>systemuser</c> is not one on what it holds itself: licensed users keep their own model.
    /// <para>#3154 (R4 D-40, owner ruling "Yes, union", 2026-12-03): EXCEPT what its A9-linked WorkforceHome contact's grants
    /// open. A systemuser reached through the stored home link whose linked contact's grants open at least one record after
    /// every veto (<see cref="CallerPrincipal.LinkedContactGrantsOpenRecords"/>, composed by the same filter, no extra read)
    /// gets the record tabs those grants open. Its own Dataverse access, and its derived contact's grants, still never do.</para>
    /// <para>#4817 rule 8: a systemuser with no separate linked home contact has no such grants, so <c>/me/entitlements</c>
    /// composes nothing for it and the answer is no without a read. Every other combination reads the composed answer, which
    /// refuses when the request did not compose it.</para>
    /// </summary>
    internal static bool IsGrantedWorkforceContact(CallerPrincipal principal) =>
        principal.Plane == CallerPrincipalPlane.Workforce
        && ((principal.IsContactPrincipal
             && (principal.ReadableProjects.Any()
                 || principal.AccessibleMatterIds.Count > 0
                 || principal.AccessibleWorkAssignmentIds.Count > 0))
            || (principal.SystemUserId is not null
                && (principal.ComposedRootTypes.Count > 0 || principal.HasSeparateLinkedHomeContact)
                && principal.LinkedContactGrantsOpenRecords));

    /// <summary>
    /// THE server-side Tier-1 check for a module-gated route (r3 task 035; review 011 K2): whether
    /// <paramref name="moduleCode"/> is in the set <see cref="ResolveAsync"/> returns for this caller — the same set
    /// <c>/me/entitlements</c> reports, from the same <see cref="ExternalAccessOptions"/> value the module descriptors are
    /// built from. A route asks this instead of re-deriving the rule from the plane or the partner switch, so the route,
    /// <c>/me</c> and the descriptor cannot drift apart. Case-insensitive on the module code; fail-closed on a blank one.
    /// </summary>
    public async Task<bool> IsEntitledAsync(
        CallerPrincipal principal, ClaimsPrincipal user, string moduleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrWhiteSpace(moduleCode))
        {
            return false;
        }

        var entitlements = await ResolveAsync(principal, user, ct).ConfigureAwait(false);
        return entitlements.Contains(moduleCode, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The <c>sprk_requesttype</c> option for Invention Submission: the one intake type a CIAM partner needs a flag for.</summary>
    public const int InventionSubmissionRequestType = 100000001;

    /// <summary>
    /// Whether this caller may submit the intake type <paramref name="requestType"/> (owner decision 2026-10-12). Workforce
    /// callers (staff and workforce contacts) may submit every type; a CIAM partner may submit every type except
    /// Invention Submission, which also needs <see cref="ExternalAccessOptions.PartnerInventionIntakeEnabled"/>. An unknown
    /// type is never available. This is a TYPE gate only: Tier-1 module entitlement to <c>legal-front-door</c> is
    /// <see cref="IsEntitledAsync"/>, asked first. The plane is the SERVER-resolved <see cref="CallerPrincipal.Plane"/>.
    /// </summary>
    public bool IsIntakeTypeAvailable(CallerPrincipal principal, int requestType)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!ExternalDataService.ServiceRequestTypes.ContainsKey(requestType))
        {
            return false;
        }

        return principal.Plane != CallerPrincipalPlane.CiamContact
            || requestType != InventionSubmissionRequestType
            || _options.PartnerInventionIntakeEnabled;
    }

    /// <summary>
    /// The intake request types this caller may submit (the <c>sprk_requesttype</c> option values, ascending): what
    /// <c>/me/entitlements</c> reports so the SPA can hide a tile the submit route would refuse. Same rule as
    /// <see cref="IsIntakeTypeAvailable"/>. It does NOT consider module entitlement - the caller of this method reports an
    /// empty list when the caller is not entitled to <c>legal-front-door</c>.
    /// </summary>
    public IReadOnlyList<int> IntakeRequestTypesFor(CallerPrincipal principal) =>
        ExternalDataService.ServiceRequestTypes.Keys
            .Where(type => IsIntakeTypeAvailable(principal, type))
            .OrderBy(type => type)
            .ToList();

    /// <summary>
    /// Resolves the caller's module entitlement codes by server-resolved principal kind (A8). CIAM → the
    /// outside-counsel set, plus <c>legal-front-door</c> when the partner switch is on; workforce → the
    /// default set ∪ the extras its App-Role claims map to through active <c>sprk_approlemodulemap</c> rows (never
    /// <c>assigned-work</c>), ∪ <c>assigned-work</c> for a contact that can read at least one record
    /// (<see cref="IsGrantedWorkforceContact"/>).
    /// </summary>
    /// <param name="principal">The resolved plane-agnostic caller (its <see cref="CallerPrincipal.Plane"/>
    /// selects the resolution term).</param>
    /// <param name="user">The caller's validated <see cref="ClaimsPrincipal"/> (source of the workforce
    /// App-Role <c>roles</c> claims). Ignored for the CIAM term.</param>
    public virtual async Task<IReadOnlyList<string>> ResolveAsync(
        CallerPrincipal principal, ClaimsPrincipal user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(principal);

        // External (CIAM) plane → the outside-counsel set, plus legal-front-door when the per-customer partner
        // service-request switch is on (FR-06). No map read, no Contact lookup.
        if (principal.Plane == CallerPrincipalPlane.CiamContact)
        {
            return _options.PartnerServiceRequestsEnabled ? PartnerServiceRequestModules : OutsideCounselModules;
        }

        // R4 task 040 (FR-24 / #2508): a workforce contact with at least one readable record also gets the record tabs.
        var recordTabs = IsGrantedWorkforceContact(principal);

        // ADR-028 A9 (task 046, finding (e)): a home principal's roles claim was issued by the CUSTOMER directory for its
        // own app registration — never Spaarke's App-Role assignment. It is ignored: the defaults only, and no map read.
        if (WorkforcePrincipalResolver.IsWorkforceHomePrincipal(user))
        {
            _logger.LogInformation(
                "[EXT-ENTITLE] Workforce home principal — roles claim ignored, default modules only (record tabs: {RecordTabs}).",
                recordTabs);
            return WithRecordTabs(WorkforceDefaultModules, recordTabs);
        }

        // Workforce plane (systemuser or workforce contact) → the default set; no map row is needed for it (A8).
        var roles = ExtractAppRoles(user);
        if (roles.Count == 0)
        {
            // No App-Roles on the token → no extras can apply, so the map is not read.
            _logger.LogInformation(
                "[EXT-ENTITLE] Workforce caller has no App-Role claims — default modules only (record tabs: {RecordTabs}).",
                recordTabs);
            return WithRecordTabs(WorkforceDefaultModules, recordTabs);
        }

        // Extras: App-Role claims ∩ active sprk_approlemodulemap, unioned onto the defaults (deterministic order). The
        // record-tab code is never a map extra on this plane: only IsGrantedWorkforceContact decides it, so a role row can
        // neither give a licensed user the record tabs nor give them to a contact with no grants (R4 task 040).
        var map = await GetActiveMapAsync(ct).ConfigureAwait(false);
        var entitlements = WorkforceDefaultModules
            .Concat(ResolveWorkforceEntitlements(roles, map)
                .Where(code => !string.Equals(code, AssignedWorkModule, StringComparison.OrdinalIgnoreCase)))
            .Concat(recordTabs ? new[] { AssignedWorkModule } : Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
        _logger.LogInformation(
            "[EXT-ENTITLE] Workforce caller with {RoleCount} App-Role(s) → {ModuleCount} module(s): {Modules}",
            roles.Count, entitlements.Count, string.Join(",", entitlements));
        return entitlements;
    }

    /// <summary>The workforce set <paramref name="modules"/>, plus <see cref="AssignedWorkModule"/> when <paramref name="recordTabs"/>.</summary>
    private static IReadOnlyList<string> WithRecordTabs(IReadOnlyList<string> modules, bool recordTabs) =>
        recordTabs ? modules.Append(AssignedWorkModule).ToList() : modules;

    /// <summary>
    /// The PURE resolution core (unit-tested directly, no Dataverse): the module codes granted by the
    /// caller's App-Roles, i.e. every active mapping whose <c>sprk_approlename</c> is one of the caller's
    /// roles, de-duplicated. Case-insensitive on role name; deterministic order.
    /// </summary>
    internal static IReadOnlyList<string> ResolveWorkforceEntitlements(
        IReadOnlyCollection<string> roles, IReadOnlyCollection<AppRoleModuleMapping> map)
    {
        var roleSet = new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase);
        return map
            .Where(m => !string.IsNullOrWhiteSpace(m.ModuleCode)
                        && !string.IsNullOrWhiteSpace(m.AppRoleName)
                        && roleSet.Contains(m.AppRoleName))
            .Select(m => m.ModuleCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Extracts the caller's Entra App-Role values from BOTH the raw <c>roles</c> claim (App-Roles land
    /// here on a v2 Entra token) and the mapped <see cref="ClaimTypes.Role"/>, de-duplicated. Returns an
    /// empty list for a null principal or a token with no roles (CIAM tokens carry none).
    /// </summary>
    internal static IReadOnlyList<string> ExtractAppRoles(ClaimsPrincipal? user)
    {
        if (user is null)
        {
            return Array.Empty<string>();
        }
        return user.FindAll("roles").Select(c => c.Value)
            .Concat(user.FindAll(ClaimTypes.Role).Select(c => c.Value))
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Loads the active <c>sprk_approlemodulemap</c> rows (App-Role → module) — Redis cache first (60s
    /// TTL, ADR-009), else an app-only Dataverse read. The map is small + global; caching it once per
    /// tenant avoids a per-request round-trip while keeping FR-08 "add a row" reflection within one TTL.
    /// virtual so an endpoint-level test can stub the Dataverse read.
    /// </summary>
    public virtual async Task<IReadOnlyList<AppRoleModuleMapping>> GetActiveMapAsync(CancellationToken ct = default)
    {
        var tenantId = ExtractTenantId();

        if (!string.IsNullOrEmpty(tenantId))
        {
            try
            {
                var cached = await _cache.GetAsync<List<AppRoleModuleMapping>>(
                    tenantId, MapResource, MapCacheId, CacheVersion, ct: ct);
                if (cached != null)
                {
                    _logger.LogDebug("[EXT-ENTITLE] Cache HIT for App-Role→module map: {Count} row(s).", cached.Count);
                    return cached;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[EXT-ENTITLE] Cache read error for App-Role→module map. Falling through to Dataverse.");
            }
        }

        var map = await QueryActiveMapAsync(ct).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(tenantId))
        {
            _ = CacheMapAsync(tenantId, map);
        }

        return map;
    }

    private async Task<IReadOnlyList<AppRoleModuleMapping>> QueryActiveMapAsync(CancellationToken ct)
    {
        try
        {
            var token = await GetAppOnlyTokenAsync(ct);
            var apiUrl = GetDataverseApiUrl();

            var query = $"{apiUrl}/sprk_approlemodulemaps" +
                        $"?$filter=statecode eq 0" +
                        $"&$select=sprk_approlename,sprk_modulecode";

            using var request = new HttpRequestMessage(HttpMethod.Get, query);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("OData-MaxVersion", "4.0");
            request.Headers.Add("OData-Version", "4.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            var response = await _httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("[EXT-ENTITLE] Dataverse query for App-Role→module map failed: {Status}", response.StatusCode);
                return Array.Empty<AppRoleModuleMapping>();
            }

            var result = await response.Content.ReadFromJsonAsync<DataverseQueryResult<MapRow>>(ct);
            var rows = result?.Value ?? new List<MapRow>();

            var map = rows
                .Where(r => !string.IsNullOrWhiteSpace(r.sprk_approlename) && !string.IsNullOrWhiteSpace(r.sprk_modulecode))
                .Select(r => new AppRoleModuleMapping { AppRoleName = r.sprk_approlename!, ModuleCode = r.sprk_modulecode! })
                .ToList();

            _logger.LogInformation("[EXT-ENTITLE] Loaded {Count} active App-Role→module mapping(s).", map.Count);
            return map;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[EXT-ENTITLE] Error querying the App-Role→module map. Returning empty (fail-closed).");
            return Array.Empty<AppRoleModuleMapping>();
        }
    }

    private async Task CacheMapAsync(string tenantId, IReadOnlyList<AppRoleModuleMapping> map)
    {
        try
        {
            await _cache.SetAsync(tenantId, MapResource, MapCacheId, CacheVersion, map.ToList(), CacheTtl);
            _logger.LogDebug("[EXT-ENTITLE] Cached App-Role→module map ({Count} row(s), TTL {Ttl}s).", map.Count, CacheTtl.TotalSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[EXT-ENTITLE] Error caching App-Role→module map. Non-critical (degrades to per-request read).");
        }
    }

    private string? ExtractTenantId()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user is null) return null;
        return user.FindFirst("tid")?.Value
            ?? user.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
    }

    private async Task<string> GetAppOnlyTokenAsync(CancellationToken ct)
    {
        if (_currentToken != null && _currentToken.Value.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
            return _currentToken.Value.Token;

        if (!await _tokenSemaphore.WaitAsync(TimeSpan.FromSeconds(30), ct))
            throw new TimeoutException("Timed out waiting for Dataverse token");

        try
        {
            if (_currentToken != null && _currentToken.Value.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
                return _currentToken.Value.Token;

            var dataverseUrl = _configuration["Dataverse:ServiceUrl"]
                ?? throw new InvalidOperationException("Dataverse:ServiceUrl is required");

            var scope = $"{dataverseUrl.TrimEnd('/')}/.default";
            _currentToken = await _credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), ct);
            return _currentToken.Value.Token;
        }
        finally
        {
            _tokenSemaphore.Release();
        }
    }

    private string GetDataverseApiUrl()
    {
        var dataverseUrl = _configuration["Dataverse:ServiceUrl"]
            ?? throw new InvalidOperationException("Dataverse:ServiceUrl is required");
        return $"{dataverseUrl.TrimEnd('/')}/api/data/v9.2";
    }

    private sealed class DataverseQueryResult<T>
    {
        [JsonPropertyName("value")]
        public List<T>? Value { get; set; }
    }

    private sealed class MapRow
    {
        [JsonPropertyName("sprk_approlename")]
        public string? sprk_approlename { get; set; }

        [JsonPropertyName("sprk_modulecode")]
        public string? sprk_modulecode { get; set; }
    }
}

/// <summary>
/// One active App-Role → module mapping (a <c>sprk_approlemodulemap</c> row projected to the two fields
/// the resolver needs). Serialized into the Redis map cache.
/// </summary>
public sealed class AppRoleModuleMapping
{
    public required string AppRoleName { get; init; }
    public required string ModuleCode { get; init; }
}
