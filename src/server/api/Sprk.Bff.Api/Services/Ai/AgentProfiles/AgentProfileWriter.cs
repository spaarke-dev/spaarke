using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// Agent profile writer (specialist-legal-agents-contracts-r2 task 030 · FR-15, FR-26, NFR-01; ADR-002, ADR-015, ADR-019).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: AgentProfileStore reads the caller's layer rows (task 011) and AgentProfileCompiler compiles and ratchet-checks layers (task 003);
//     nothing writes sprk_agentprofile or sprk_agentprofileversion, and the tables give users no Create or Write privilege (docs/data-model).
//   Extension: it is the one write path and adds no second compiler, ratchet or caller resolver. It validates the layer body against the schema's
//     shape, calls AgentProfileCompiler.Compile over the layers above the one being written, and refuses the write when the compiler reports
//     a violation attributed to the new layer. The caller comes from ICallerSystemUserResolver, the same as the resolver's. Its reads reuse the
//     store's column and layer constants.
//   Cost of doing nothing: the profile page (FR-26) can show a profile but not change it, and an edit cannot be checked on the server: a client
//     write would be the only guard, so a lower layer could loosen a firm position (FR-15).
//
// PLACEMENT JUSTIFICATION (.claude/constraints/bff-extensions.md): Services/Ai/AgentProfiles beside the compiler, store and resolver (ADR-013
// in-zone AI code); a Dataverse write on the request path, so it belongs in the BFF (ADR-002, ADR-052). No new package, no background work.
//
// THE INVARIANTS, each with one owner here (docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md section 5):
//   - A version row is written once and never edited: every put, rollback and import creates a NEW version row and moves sprk_activeversion in the
//     same transaction. No code path updates a version row.
//   - Only the Person layer (the caller's own) and the Matter layer (the route's matter, after the route filter proved the caller's rights) are
//     written. A Firm or Role layer is refused (LAYER_READ_ONLY): admin gating is an unresolved ADR-028 review (task 030 escalation).
//   - A write that a lower layer's compile would report as a violation (a lowered floor, widened tools or tiers, an override of a locked firm
//     position, a lock outside the firm, a source naming another layer, an invalid or duplicate position) is refused whole. A rollback and an import
//     are checked exactly like a put, against the layers in force NOW (never the ones in force when the old version was written).
//   - A Person row is found by sprk_owneruser = the token's user, a Matter row by sprk_matter; the query is filtered and every returned row is
//     checked again in code (the BFF reads with its own identity, so Dataverse row security protects nothing here). A row that fails the check
//     refuses the write (PROFILE_INVALID); another attorney's row is never written.
//   - The writer never sets sprk_roleprofile, never creates or activates a Firm row, never leaves sprk_practicekey set, and never sets ownerid
//     (no assign to a person on any row: the BFF application user owns every row it creates).
//   - A new Person or Matter row gets a deterministic id (a name-based UUID over the layer and the owner or matter), so two concurrent first
//     writes cannot make two active rows (the store refuses a layer that has two); the second create fails on the primary key.
//   - Nothing in a log: ids and counts only (ADR-015). A refusal names kinds and ids (topic id and side, tool, tier), never position text.
// =============================================================================

/// <summary>The stable refusal codes of the write path (beside <see cref="AgentProfileResolutionCodes"/>, which it reuses for identity and data problems).</summary>
public static class AgentProfileWriteCodes
{
    /// <summary>A Firm or Role layer was the target. They are read-only through the BFF endpoints.</summary>
    public const string LayerReadOnly = "LAYER_READ_ONLY";

    /// <summary>The body is not a layer body of the agent-positions schema (not JSON, an unknown member, a missing required member, a wrong type, too large).</summary>
    public const string SchemaInvalid = "SCHEMA_INVALID";

    /// <summary>The body's <c>layer</c> is not the layer the route writes.</summary>
    public const string LayerMismatch = "LAYER_MISMATCH";

    /// <summary>The ratchet refused the layer: it would loosen something above it, or a position is invalid. The violations are listed.</summary>
    public const string RatchetRefused = "RATCHET_REFUSED";

    /// <summary>The compiled profile would state more positions for one agreement type than the compiler allows.</summary>
    public const string TooManyPositions = "TOO_MANY_POSITIONS";

    /// <summary>The version to roll back to does not exist, or is not one of this layer's own versions. The two are the same answer.</summary>
    public const string VersionNotFound = "VERSION_NOT_FOUND";

    /// <summary>The write named the version it was based on and the layer has moved on since.</summary>
    public const string VersionConflict = "VERSION_CONFLICT";

    /// <summary>The layer already has the most versions a profile row can hold.</summary>
    public const string VersionLimit = "VERSION_LIMIT";

    /// <summary>The profile row changed between the read and the write (another writer). Nothing was written; read again.</summary>
    public const string ProfileChanged = "PROFILE_CHANGED";

    /// <summary>The caller's layer row exists but is inactive. It is not reactivated here.</summary>
    public const string ProfileInactive = "PROFILE_INACTIVE";

    /// <summary>The write did not answer (a timeout can land after the commit). Read the profile before retrying.</summary>
    public const string WriteOutcomeUnknown = "PROFILE_WRITE_UNKNOWN";

    /// <summary>The <c>legal-profile.md</c> has no usable <c>## House positions</c> (or the side is not one of the schema's).</summary>
    public const string ImportInvalid = "IMPORT_INVALID";
}

/// <summary>The version a write created.</summary>
/// <param name="ProfileId">The <c>sprk_agentprofile</c> row (created by this write when the layer had none).</param>
/// <param name="VersionId">The new <c>sprk_agentprofileversion</c> row, now the row's active version.</param>
/// <param name="VersionNumber">The number within the profile, from 1.</param>
public sealed record AgentProfileVersionInfo(Guid ProfileId, Guid VersionId, int VersionNumber);

/// <summary>The outcome of a write: the new version and the profile compiled with it, or one refusal code. Never both.</summary>
public sealed record AgentProfileWriteResult
{
    /// <summary>The version written; null when refused.</summary>
    public AgentProfileVersionInfo? Written { get; init; }

    /// <summary>The profile compiled over the layers the new one was checked against (firm, the caller's role for a person layer, then the new layer).</summary>
    public CompiledAgentProfile? Compiled { get; init; }

    /// <summary>One of <see cref="AgentProfileWriteCodes"/> or <see cref="AgentProfileResolutionCodes"/>; null when written.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>An identifier-only explanation of a refusal; null when written.</summary>
    public string? Detail { get; init; }

    /// <summary>What the ratchet refused in the new layer (only with <see cref="AgentProfileWriteCodes.RatchetRefused"/>). Ids only, never position text.</summary>
    public IReadOnlyList<RatchetViolation> Violations { get; init; } = [];

    /// <summary>What an import read (set for an import, written or refused after it read the file).</summary>
    public HouseImportResult? Import { get; init; }

    /// <summary>True when a version was written.</summary>
    [MemberNotNullWhen(true, nameof(Written), nameof(Compiled))]
    public bool IsWritten => Written is not null && Compiled is not null;

    internal static AgentProfileWriteResult Refused(string code, string detail, IReadOnlyList<RatchetViolation>? violations = null) =>
        new() { RefusalCode = code, Detail = detail, Violations = violations ?? [] };
}

/// <summary>One stored version of a layer, without its body.</summary>
/// <param name="VersionId">The <c>sprk_agentprofileversion</c> row.</param>
/// <param name="VersionNumber">The number within the profile.</param>
/// <param name="Active">True for the version the row names as in force.</param>
/// <param name="CreatedOn">When it was written.</param>
/// <param name="ModelTier">The model tier it compiled to (<see cref="AiModelTier"/> name), when recorded.</param>
public sealed record AgentProfileVersionSummary(Guid VersionId, int VersionNumber, bool Active, DateTime? CreatedOn, string? ModelTier);

/// <summary>One layer the caller may edit (person, or the route's matter): its row and versions, newest first. A layer with no row has none of either.</summary>
/// <param name="Layer">Person or matter.</param>
/// <param name="ProfileId">The row, or null when the layer has never been written.</param>
/// <param name="ActiveVersionNumber">The number of the version in force, or null.</param>
/// <param name="Versions">Every stored version, newest first.</param>
public sealed record AgentProfileEditableLayer(
    ProfileLayerKind Layer, Guid? ProfileId, int? ActiveVersionNumber, IReadOnlyList<AgentProfileVersionSummary> Versions);

/// <summary>The caller's editable layers, or a refusal.</summary>
public sealed record AgentProfileEditableResult
{
    /// <summary>The person layer, then the matter layer when a matter was given; empty when refused.</summary>
    public IReadOnlyList<AgentProfileEditableLayer> Layers { get; init; } = [];

    /// <summary>A refusal code; null when read.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>An identifier-only explanation of a refusal; null when read.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// Writes the caller's Person layer and a matter's Matter layer as new versions of <c>sprk_agentprofileversion</c>, ratchet-checked on the
/// server; rolls a layer back to an earlier version; imports a <c>legal-profile.md</c>. Scoped, because <see cref="ICallerSystemUserResolver"/> is.
/// </summary>
/// <remarks>
/// <para><b>Matter access is not checked here.</b> A Matter-layer write or read is for one matter's team, so the route must prove the caller's
/// rights on that <c>sprk_matter</c> first (uac-r2 <c>CR2-AGENTPROFILE</c>): <c>AddRecordRouteAccessAuthorizationFilter</c> on the matter routes
/// (Read to view, Write to change, as the caller over OBO, fail closed, the same 404 for an unknown and a denied matter). The writer takes the
/// matter id as given, as <see cref="AgentProfileStore"/> does.</para>
/// <para><b>Which layers a write is checked against.</b> A person layer: the firm layer and the caller's role layer (their own chain). A matter
/// layer: the firm layer only, because a matter layer is shared by everyone on the matter and its validity must not depend on who saved it. At
/// run time every caller's compile still applies that caller's own tighter layers, and the ratchet never lets any layer loosen.</para>
/// <para><b>Concurrency.</b> The new version row and the move of <c>sprk_activeversion</c> are one transaction, conditional on the profile row's
/// version; two writers cannot both succeed from the same state. A write may also state the version it is based on (<c>baseVersion</c>) and is
/// refused with VERSION_CONFLICT when the layer has moved.</para>
/// <para><b>Cache.</b> The caller's own cached layer rows (<see cref="AgentProfileResolver"/>, 90 s) are evicted after a write so the author's next
/// run sees it. Other attorneys on the same matter see a matter-layer change within that window.</para>
/// </remarks>
public sealed class AgentProfileWriter
{
    /// <summary>The widest a stored layer body may be: <c>sprk_layerjson</c>'s column limit.</summary>
    internal const int MaxLayerJsonLength = 1_000_000;

    /// <summary>The longest <c>legal-profile.md</c> the import reads.</summary>
    internal const int MaxImportLength = 200_000;

    /// <summary>The most versions a profile row holds (<c>sprk_versionnumber</c> is 1 to 10000).</summary>
    internal const int MaxVersionNumber = 10_000;

    private const string NameColumn = "sprk_name";
    private const string VersionNumberColumn = AgentProfileStore.VersionNumberColumn;
    private const string ModelTierColumn = "sprk_modeltier";
    private const string CompiledJsonColumn = "sprk_compiledjson";
    private const string RatchetResultColumn = "sprk_ratchetresult";
    private const string CreatedOnColumn = "createdon";

    /// <summary>The members a layer body may state (the agent-positions schema: <c>additionalProperties: false</c>).</summary>
    private static readonly HashSet<string> BodyMembers = new(StringComparer.Ordinal)
    {
        "layer", "profileVersion", "gateFloor", "allowedTools", "allowedModelTiers", "defaultModelTier", "positions",
    };

    private static readonly JsonSerializerOptions StoredJson = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly IDataverseService _dataverse;
    private readonly AgentProfileStore _store;
    private readonly AgentProfileCompiler _compiler;
    private readonly ICallerSystemUserResolver _callers;
    private readonly ITenantCache _cache;
    private readonly ILogger<AgentProfileWriter> _logger;

    public AgentProfileWriter(
        IDataverseService dataverse,
        AgentProfileStore store,
        AgentProfileCompiler compiler,
        ICallerSystemUserResolver callers,
        ITenantCache cache,
        ILogger<AgentProfileWriter> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
        _callers = callers ?? throw new ArgumentNullException(nameof(callers));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // =============================================================================================================
    // Public operations
    // =============================================================================================================

    /// <summary>
    /// Writes <paramref name="body"/> as a new version of the caller's person layer (<paramref name="kind"/> Person, no matter) or of
    /// <paramref name="matterId"/>'s matter layer (<paramref name="kind"/> Matter).
    /// </summary>
    /// <param name="caller">The signed-in principal; the only input that selects whose person layer is written.</param>
    /// <param name="kind">Person or Matter; Firm and Role are refused with <see cref="AgentProfileWriteCodes.LayerReadOnly"/>.</param>
    /// <param name="matterId">The matter, for a matter layer; the route has already proved the caller's rights on it.</param>
    /// <param name="body">The layer body (schema <c>agent-positions</c>), as sent.</param>
    /// <param name="baseVersion">The version number the author edited from, or null to write over whatever is in force.</param>
    /// <param name="ct">Cancellation token.</param>
    public Task<AgentProfileWriteResult> PutAsync(
        ClaimsPrincipal? caller, ProfileLayerKind kind, Guid? matterId, JsonElement body, int? baseVersion, CancellationToken ct) =>
        ExecuteAsync(caller, kind, matterId, "put", baseVersion, (_, _) => Task.FromResult(ParseBody(body, kind)), ct);

    /// <summary>
    /// Creates a new version of the layer that copies the body of <paramref name="versionId"/> (one of this layer's own versions) and makes it
    /// the version in force. Checked against the layers in force now. The old version row is untouched.
    /// </summary>
    public Task<AgentProfileWriteResult> RollbackAsync(
        ClaimsPrincipal? caller, ProfileLayerKind kind, Guid? matterId, Guid versionId, CancellationToken ct) =>
        ExecuteAsync(caller, kind, matterId, "rollback", baseVersion: null, async (target, token) =>
        {
            if (versionId == Guid.Empty || target.Row is null)
            {
                return Choice.Refuse(AgentProfileWriteCodes.VersionNotFound, "version-not-found");
            }

            var version = (await ReadVersionsAsync([target.Row.Id], withBody: true, versionId, token).ConfigureAwait(false)).FirstOrDefault();

            // An unknown id, another profile's version (another attorney's, another matter's) and an inactive one are the same answer.
            if (version is null || version.ProfileId != target.Row.Id || !version.Active || string.IsNullOrWhiteSpace(version.LayerJson))
            {
                return Choice.Refuse(AgentProfileWriteCodes.VersionNotFound, "version-not-found");
            }

            var old = AgentProfileResolver.TryParse(version.LayerJson);
            return old is null || old.Kind != kind
                ? Choice.Refuse(AgentProfileWriteCodes.SchemaInvalid, "stored-version-body-invalid")
                : Choice.Use(old);
        }, ct);

    /// <summary>
    /// Imports the <c>## House positions</c> of a <c>legal-profile.md</c> into the caller's person layer, for <paramref name="side"/>: one position per
    /// line, merged into the current person layer (a position for the same topic and side is replaced; every other position and the layer's
    /// authority settings stay), as a new version. One-way (D-A15). Validated and ratchet-checked exactly like a put.
    /// </summary>
    public async Task<AgentProfileWriteResult> ImportAsync(ClaimsPrincipal? caller, string? markdown, string? side, CancellationToken ct)
    {
        if (side is null || !AgentProfileCompiler.Sides.Contains(side))
        {
            return AgentProfileWriteResult.Refused(AgentProfileWriteCodes.ImportInvalid, "side-not-one-of-the-schemas-sides");
        }

        if (string.IsNullOrWhiteSpace(markdown) || markdown.Length > MaxImportLength)
        {
            return AgentProfileWriteResult.Refused(AgentProfileWriteCodes.ImportInvalid, "profile-text-empty-or-too-large");
        }

        var import = AgentProfileHouseImport.Read(markdown, side);
        if (!import.SectionFound || import.Positions.Count == 0)
        {
            return AgentProfileWriteResult.Refused(AgentProfileWriteCodes.ImportInvalid, import.SectionFound ? "no-usable-house-positions" : "no-house-positions-section") with
            {
                Import = import,
            };
        }

        var result = await ExecuteAsync(caller, ProfileLayerKind.Person, null, "import", baseVersion: null, async (target, token) =>
        {
            var current = new ProfileLayer { Kind = ProfileLayerKind.Person };
            if (target.Row?.ActiveVersionId is { } activeId)
            {
                var active = (await ReadVersionsAsync([target.Row.Id], withBody: true, activeId, token).ConfigureAwait(false)).FirstOrDefault();
                var parsed = active?.LayerJson is { } json ? AgentProfileResolver.TryParse(json) : null;
                if (parsed is null || parsed.Kind != ProfileLayerKind.Person)
                {
                    return Choice.Refuse(AgentProfileResolutionCodes.ProfileInvalid, $"layer-body-invalid:{target.Row.Id}");
                }

                current = parsed;
            }

            var merged = (current.Positions ?? []).ToList();
            foreach (var imported in import.Positions)
            {
                var at = merged.FindIndex(p => p is not null
                    && string.Equals(p.TopicId, imported.TopicId, StringComparison.Ordinal)
                    && string.Equals(p.OnBehalfOf, imported.OnBehalfOf, StringComparison.Ordinal));
                if (at >= 0)
                {
                    merged[at] = imported;
                }
                else
                {
                    merged.Add(imported);
                }
            }

            return Choice.Use(current with { Positions = merged });
        }, ct).ConfigureAwait(false);

        return result with { Import = import };
    }

    /// <summary>
    /// The caller's editable layers: their person row and versions and, when <paramref name="matterId"/> is given, the matter's. The route has
    /// already proved the caller's Read on that matter.
    /// </summary>
    public async Task<AgentProfileEditableResult> ListEditableAsync(Guid systemUserId, Guid? matterId, CancellationToken ct)
    {
        if (systemUserId == Guid.Empty || matterId == Guid.Empty)
        {
            return new AgentProfileEditableResult { RefusalCode = AgentProfileResolutionCodes.ProfileInvalid, Detail = "empty-id" };
        }

        var layers = new List<AgentProfileEditableLayer>();
        var rows = new List<(ProfileLayerKind Kind, ProfileRow? Row)>();
        foreach (var kind in matterId is null ? new[] { ProfileLayerKind.Person } : new[] { ProfileLayerKind.Person, ProfileLayerKind.Matter })
        {
            var lookup = await FindRowAsync(kind, systemUserId, kind == ProfileLayerKind.Matter ? matterId : null, ct).ConfigureAwait(false);
            if (lookup.Fault is not null)
            {
                return new AgentProfileEditableResult { RefusalCode = AgentProfileResolutionCodes.ProfileInvalid, Detail = lookup.Fault };
            }

            // An inactive row is shown as not editable: it has no active layer to roll back from.
            rows.Add((kind, lookup.Row));
        }

        var ids = rows.Where(r => r.Row is not null).Select(r => r.Row!.Id).ToList();
        var versions = ids.Count == 0 ? [] : await ReadVersionsAsync(ids, withBody: false, onlyVersionId: null, ct).ConfigureAwait(false);
        foreach (var (kind, row) in rows)
        {
            var own = row is null
                ? []
                : versions.Where(v => v.ProfileId == row.Id).OrderByDescending(v => v.Number).ToList();
            var activeNumber = row?.ActiveVersionId is { } active ? own.FirstOrDefault(v => v.Id == active)?.Number : null;
            layers.Add(new AgentProfileEditableLayer(
                kind,
                row?.Id,
                activeNumber,
                own.Select(v => new AgentProfileVersionSummary(
                    v.Id, v.Number, v.Id == row!.ActiveVersionId, v.CreatedOn, ModelTierName(v.ModelTier))).ToList()));
        }

        return new AgentProfileEditableResult { Layers = layers };
    }

    // =============================================================================================================
    // The one write pipeline
    // =============================================================================================================

    private async Task<AgentProfileWriteResult> ExecuteAsync(
        ClaimsPrincipal? caller,
        ProfileLayerKind kind,
        Guid? matterId,
        string source,
        int? baseVersion,
        Func<Target, CancellationToken, Task<Choice>> chooseLayer,
        CancellationToken ct)
    {
        // ---- 1. Which layer. Firm and Role are never written here. ------------------------------------------------------------
        if (kind is not (ProfileLayerKind.Person or ProfileLayerKind.Matter))
        {
            return Refuse(AgentProfileWriteCodes.LayerReadOnly, "firm-and-role-layers-are-read-only");
        }

        if ((kind == ProfileLayerKind.Matter) != matterId.HasValue || matterId == Guid.Empty)
        {
            return Refuse(AgentProfileWriteCodes.SchemaInvalid, "matter-id-required-for-a-matter-layer-and-only-for-it");
        }

        // ---- 2. Who. The only input that selects whose person layer is written is the token's user. -------------------------------
        var identity = await _callers.ResolveAsync(caller, ct).ConfigureAwait(false);
        if (!identity.IsResolved || !Guid.TryParse(identity.SystemUserId, out var systemUserId) || systemUserId == Guid.Empty)
        {
            return Refuse(AgentProfileResolutionCodes.CallerUnresolved, identity.UnresolvedReason ?? "no-systemuser");
        }

        // ---- 3. The layers above the one being written, as stored now. ------------------------------------------------------------
        StoredProfileLayers stored;
        try
        {
            stored = await _store.ReadLayersAsync(systemUserId, matterId: null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("AgentProfileWriter: the profile store could not be read ({ExceptionType}); nothing was written.", ex.GetType().Name);
            return Refuse(AgentProfileResolutionCodes.ProfileUnavailable, "store-read-failed");
        }

        if (stored.Faults.Count > 0)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, string.Join(";", stored.Faults));
        }

        var above = new List<ProfileLayer>();
        foreach (var stage in stored.Layers.Where(l => l.Kind == ProfileLayerKind.Firm || (kind == ProfileLayerKind.Person && l.Kind == ProfileLayerKind.Role)))
        {
            var layer = AgentProfileResolver.TryParse(stage.LayerJson);
            if (layer is null || layer.Kind != stage.Kind)
            {
                return Refuse(AgentProfileResolutionCodes.ProfileInvalid, $"layer-body-invalid:{stage.ProfileId}");
            }

            above.Add(layer);
        }

        if (!above.Any(l => l.Kind == ProfileLayerKind.Firm))
        {
            return Refuse(AgentProfileResolutionCodes.NoProfile, "no-firm-layer");
        }

        // ---- 4. The row being written, and the layer to write. ---------------------------------------------------------------------
        var lookup = await FindRowAsync(kind, systemUserId, matterId, ct).ConfigureAwait(false);
        if (lookup.Fault is not null)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, lookup.Fault);
        }

        if (lookup.InactiveOnly)
        {
            return Refuse(AgentProfileWriteCodes.ProfileInactive, "profile-row-inactive");
        }

        var target = new Target(systemUserId, lookup.Row);
        var choice = await chooseLayer(target, ct).ConfigureAwait(false);
        if (choice.Layer is null)
        {
            return Refuse(choice.Code!, choice.Detail!);
        }

        var next = choice.Layer;

        // ---- 5. The version the author edited from. -----------------------------------------------------------------------------------
        var versions = lookup.Row is null
            ? []
            : await ReadVersionsAsync([lookup.Row.Id], withBody: false, onlyVersionId: null, ct).ConfigureAwait(false);
        if (baseVersion is { } based)
        {
            var inForce = lookup.Row?.ActiveVersionId is { } activeId ? versions.FirstOrDefault(v => v.Id == activeId)?.Number ?? 0 : 0;
            if (based != inForce)
            {
                return Refuse(AgentProfileWriteCodes.VersionConflict, $"layer-is-at-version-{inForce}");
            }
        }

        var nextNumber = (versions.Count == 0 ? 0 : versions.Max(v => v.Number)) + 1;
        if (nextNumber > MaxVersionNumber)
        {
            return Refuse(AgentProfileWriteCodes.VersionLimit, "version-limit-reached");
        }

        // ---- 6. The ratchet, against the layers in force now. -------------------------------------------------------------------------
        var canonicalJson = JsonSerializer.Serialize(next);
        if (canonicalJson.Length > MaxLayerJsonLength)
        {
            return Refuse(AgentProfileWriteCodes.SchemaInvalid, "layer-body-too-large");
        }

        var compiled = _compiler.Compile([.. above, next]);
        if (!compiled.IsCompiled)
        {
            var refusal = compiled.Refusal!;
            return refusal.Code switch
            {
                AgentProfileRefusalCode.TooManyPositions => Refuse(AgentProfileWriteCodes.TooManyPositions, refusal.Detail),
                AgentProfileRefusalCode.NoFirmLayer => Refuse(AgentProfileResolutionCodes.NoProfile, "no-firm-layer"),
                _ => Refuse(AgentProfileResolutionCodes.ProfileInvalid, $"compile-refused:{refusal.Code}"),
            };
        }

        // Every violation attributed to the new layer refuses the write: the ratchet would have ignored the change, and a stored layer must
        // say what it does. A violation of a layer above (already stored) is not this write's.
        var violations = compiled.Violations.Where(v => v.Layer == kind).ToList();
        if (violations.Count > 0)
        {
            _logger.LogInformation(
                "AgentProfileWriter: refused a {Source} of the {Layer} layer: {ViolationCount} ratchet violation(s) ({Kinds}).",
                source, AgentProfileCompiler.LayerName(kind), violations.Count, string.Join(",", violations.Select(v => v.Kind).Distinct()));
            return Refuse(AgentProfileWriteCodes.RatchetRefused, $"{violations.Count}-ratchet-violation(s)", violations);
        }

        // ---- 7. One transaction: the row when new, the new version, and the move of sprk_activeversion. ------------------------------
        var profile = compiled.Profile;
        var profileId = lookup.Row?.Id ?? NewRowId(kind, systemUserId, matterId);
        var versionId = Guid.NewGuid();
        var layerLabel = kind == ProfileLayerKind.Person ? "Person profile" : "Matter profile";
        var requests = new List<OrganizationRequest>();
        if (lookup.Row is null)
        {
            requests.Add(new CreateRequest { Target = NewProfileRow(kind, profileId, layerLabel, systemUserId, matterId) });
        }

        requests.Add(new CreateRequest
        {
            Target = new Entity(AgentProfileStore.VersionEntity, versionId)
            {
                [NameColumn] = Truncate($"{lookup.Row?.Name ?? layerLabel} v{nextNumber}", 200),
                [AgentProfileStore.VersionProfileColumn] = new EntityReference(AgentProfileStore.ProfileEntity, profileId),
                [VersionNumberColumn] = nextNumber,
                [AgentProfileStore.LayerJsonColumn] = canonicalJson,
                [CompiledJsonColumn] = JsonSerializer.Serialize(profile, StoredJson),
                [RatchetResultColumn] = JsonSerializer.Serialize(
                    new { result = "passed", violations = Array.Empty<string>(), overrides = profile.Overrides, compiler = AgentProfileCompiler.CompilerVersion },
                    StoredJson),
                [ModelTierColumn] = new OptionSetValue((int)profile.DefaultModelTier),
            },
        });

        var move = new Entity(AgentProfileStore.ProfileEntity, profileId)
        {
            [AgentProfileStore.ActiveVersionColumn] = new EntityReference(AgentProfileStore.VersionEntity, versionId),
        };
        var concurrency = ConcurrencyBehavior.Default;
        if (lookup.Row?.RowVersion is { } rowVersion)
        {
            move.RowVersion = rowVersion;
            concurrency = ConcurrencyBehavior.IfRowVersionMatches;
        }

        requests.Add(new UpdateRequest { Target = move, ConcurrencyBehavior = concurrency });

        try
        {
            await _dataverse.ExecuteTransactionAsync(requests, ct).ConfigureAwait(false);
        }
        catch (DataverseTransactionException ex)
        {
            _logger.LogWarning(
                "AgentProfileWriter: the {Layer} write was not applied (failedRequest {FailedRequestIndex}, outcomeUnknown {OutcomeUnknown}).",
                AgentProfileCompiler.LayerName(kind), ex.FailedRequestIndex, ex.OutcomeUnknown);
            return ex.OutcomeUnknown
                ? Refuse(AgentProfileWriteCodes.WriteOutcomeUnknown, "write-outcome-unknown")
                : Refuse(AgentProfileWriteCodes.ProfileChanged, "profile-changed-since-read");
        }

        _logger.LogInformation(
            "AgentProfileWriter: {Source} wrote {Layer} version {VersionNumber} (profile {ProfileId}, version {VersionId}, {PositionCount} positions).",
            source, AgentProfileCompiler.LayerName(kind), nextNumber, profileId, versionId, next.Positions?.Count ?? 0);

        await EvictAsync(caller, systemUserId, matterId, ct).ConfigureAwait(false);

        return new AgentProfileWriteResult
        {
            Written = new AgentProfileVersionInfo(profileId, versionId, nextNumber),
            Compiled = profile,
        };
    }

    private AgentProfileWriteResult Refuse(string code, string detail, IReadOnlyList<RatchetViolation>? violations = null)
    {
        _logger.LogDebug("AgentProfileWriter: refused with {RefusalCode} ({Detail}).", code, detail);
        return AgentProfileWriteResult.Refused(code, detail, violations);
    }

    // =============================================================================================================
    // Body validation
    // =============================================================================================================

    /// <summary>
    /// A layer body as the schema describes it: an object with only the schema's members, <c>layer</c> and <c>positions</c> present, every value
    /// of its type. Whether the values are valid (topic ids, sides, text rules) is the compiler's, applied by the ratchet check, so there is one rule.
    /// </summary>
    internal static Choice ParseBody(JsonElement body, ProfileLayerKind expected)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Choice.Refuse(AgentProfileWriteCodes.SchemaInvalid, "the-layer-body-must-be-a-json-object");
        }

        foreach (var member in body.EnumerateObject())
        {
            if (!BodyMembers.Contains(member.Name))
            {
                return Choice.Refuse(AgentProfileWriteCodes.SchemaInvalid, "the-layer-body-has-a-member-the-schema-does-not-allow");
            }
        }

        if (!body.TryGetProperty("layer", out _) || !body.TryGetProperty("positions", out var positions) || positions.ValueKind != JsonValueKind.Array)
        {
            return Choice.Refuse(AgentProfileWriteCodes.SchemaInvalid, "layer-and-positions-are-required");
        }

        ProfileLayer? layer;
        try
        {
            layer = body.Deserialize<ProfileLayer>();
        }
        catch (JsonException)
        {
            return Choice.Refuse(AgentProfileWriteCodes.SchemaInvalid, "the-layer-body-does-not-match-the-schema");
        }

        if (layer is null)
        {
            return Choice.Refuse(AgentProfileWriteCodes.SchemaInvalid, "the-layer-body-is-empty");
        }

        return layer.Kind != expected
            ? Choice.Refuse(AgentProfileWriteCodes.LayerMismatch, $"this-route-writes-the-{AgentProfileCompiler.LayerName(expected)}-layer")
            : Choice.Use(layer);
    }

    // =============================================================================================================
    // Reads
    // =============================================================================================================

    /// <summary>The caller's Person row, or the matter's Matter row: the query is filtered, then every returned row is checked again.</summary>
    private async Task<RowLookup> FindRowAsync(ProfileLayerKind kind, Guid systemUserId, Guid? matterId, CancellationToken ct)
    {
        var layerValue = kind == ProfileLayerKind.Person ? AgentProfileStore.PersonLayerValue : AgentProfileStore.MatterLayerValue;
        var query = new QueryExpression(AgentProfileStore.ProfileEntity)
        {
            ColumnSet = new ColumnSet(
                NameColumn, AgentProfileStore.LayerColumn, AgentProfileStore.OwnerUserColumn, AgentProfileStore.MatterColumn,
                AgentProfileStore.ActiveVersionColumn, AgentProfileStore.StateColumn),
            NoLock = true,
        };
        query.Criteria.AddCondition(AgentProfileStore.LayerColumn, ConditionOperator.Equal, layerValue);
        if (kind == ProfileLayerKind.Person)
        {
            query.Criteria.AddCondition(AgentProfileStore.OwnerUserColumn, ConditionOperator.Equal, systemUserId);
        }
        else
        {
            query.Criteria.AddCondition(AgentProfileStore.MatterColumn, ConditionOperator.Equal, matterId!.Value);
        }

        var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var active = new List<ProfileRow>();
        var inactive = 0;
        foreach (var row in (IEnumerable<Entity>?)result?.Entities ?? Array.Empty<Entity>())
        {
            // The second check: the row is the layer, and the caller's (or the matter's) own. The BFF reads with its own identity.
            var mine = row.GetAttributeValue<OptionSetValue>(AgentProfileStore.LayerColumn)?.Value == layerValue
                && (kind == ProfileLayerKind.Person
                    ? row.GetAttributeValue<EntityReference>(AgentProfileStore.OwnerUserColumn)?.Id == systemUserId
                    : row.GetAttributeValue<EntityReference>(AgentProfileStore.MatterColumn)?.Id == matterId);
            if (!mine)
            {
                return new RowLookup(null, false, $"profile-row-not-the-targets:{row.Id}");
            }

            if (row.GetAttributeValue<OptionSetValue>(AgentProfileStore.StateColumn)?.Value == AgentProfileStore.ActiveState)
            {
                active.Add(new ProfileRow(
                    row.Id,
                    row.GetAttributeValue<string>(NameColumn),
                    row.GetAttributeValue<EntityReference>(AgentProfileStore.ActiveVersionColumn)?.Id,
                    row.RowVersion));
            }
            else
            {
                inactive++;
            }
        }

        // A second active row for one owner or matter is what the store refuses; it is never chosen between here.
        return active.Count > 1
            ? new RowLookup(null, false, $"more-than-one-active-row:{string.Join(",", active.Select(r => r.Id))}")
            : new RowLookup(active.FirstOrDefault(), active.Count == 0 && inactive > 0, null);
    }

    /// <summary>The stored versions of <paramref name="profileIds"/>, or just <paramref name="onlyVersionId"/> among them. The body only when asked.</summary>
    private async Task<IReadOnlyList<VersionRow>> ReadVersionsAsync(
        IReadOnlyCollection<Guid> profileIds, bool withBody, Guid? onlyVersionId, CancellationToken ct)
    {
        var columns = new List<string>
        {
            AgentProfileStore.VersionProfileColumn, VersionNumberColumn, ModelTierColumn, CreatedOnColumn, AgentProfileStore.StateColumn,
        };
        if (withBody)
        {
            columns.Add(AgentProfileStore.LayerJsonColumn);
        }

        var query = new QueryExpression(AgentProfileStore.VersionEntity) { ColumnSet = new ColumnSet(columns.ToArray()), NoLock = true };
        if (onlyVersionId is { } versionId)
        {
            query.Criteria.AddCondition(AgentProfileStore.VersionIdColumn, ConditionOperator.Equal, versionId);
        }
        else
        {
            query.Criteria.AddCondition(AgentProfileStore.VersionProfileColumn, ConditionOperator.In, profileIds.Cast<object>().ToArray());
        }

        var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return ((IEnumerable<Entity>?)result?.Entities ?? Array.Empty<Entity>())
            .Where(e => e.GetAttributeValue<EntityReference>(AgentProfileStore.VersionProfileColumn) is not null)
            .Select(e => new VersionRow(
                e.Id,
                e.GetAttributeValue<EntityReference>(AgentProfileStore.VersionProfileColumn)!.Id,
                e.GetAttributeValue<int?>(VersionNumberColumn) ?? 0,
                e.GetAttributeValue<DateTime?>(CreatedOnColumn),
                e.GetAttributeValue<OptionSetValue>(ModelTierColumn)?.Value,
                e.GetAttributeValue<OptionSetValue>(AgentProfileStore.StateColumn)?.Value == AgentProfileStore.ActiveState,
                withBody ? e.GetAttributeValue<string>(AgentProfileStore.LayerJsonColumn) : null))
            .ToList();
    }

    private static string? ModelTierName(int? value) =>
        value is { } v && Enum.IsDefined((AiModelTier)v) ? ((AiModelTier)v).ToString() : null;

    // =============================================================================================================
    // Row building and cache
    // =============================================================================================================

    /// <summary>
    /// A new Person or Matter row: its layer, its one owner or matter, and nothing else. Never <c>ownerid</c> (the BFF application user owns the
    /// row), never <c>sprk_roleprofile</c> (no path here sets a role link), never <c>sprk_practicekey</c>, never an active version (the same
    /// transaction sets it).
    /// </summary>
    private static Entity NewProfileRow(ProfileLayerKind kind, Guid profileId, string name, Guid systemUserId, Guid? matterId)
    {
        var row = new Entity(AgentProfileStore.ProfileEntity, profileId)
        {
            [NameColumn] = name,
            [AgentProfileStore.LayerColumn] = new OptionSetValue(
                kind == ProfileLayerKind.Person ? AgentProfileStore.PersonLayerValue : AgentProfileStore.MatterLayerValue),
        };
        if (kind == ProfileLayerKind.Person)
        {
            row[AgentProfileStore.OwnerUserColumn] = new EntityReference("systemuser", systemUserId);
        }
        else
        {
            row[AgentProfileStore.MatterColumn] = new EntityReference("sprk_matter", matterId!.Value);
        }

        return row;
    }

    /// <summary>
    /// The id of a new row: a name-based UUID (version 5 layout, SHA-256 truncated) over the layer and its owner or matter, so the same owner
    /// or matter always gets the same id and a second concurrent create fails on the primary key instead of making a second active row.
    /// </summary>
    internal static Guid NewRowId(ProfileLayerKind kind, Guid systemUserId, Guid? matterId)
    {
        var key = kind == ProfileLayerKind.Person ? $"agentprofile|person|{systemUserId:D}" : $"agentprofile|matter|{matterId!.Value:D}";
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        var bytes = new byte[16];
        Array.Copy(hash, bytes, 16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Evicts the caller's cached layer rows (no-matter, and the matter's when one was written) so their next run sees the change.</summary>
    private async Task EvictAsync(ClaimsPrincipal? caller, Guid systemUserId, Guid? matterId, CancellationToken ct)
    {
        var tenantId = TenantResolution.ResolveTenantId(caller);
        if (tenantId is null)
        {
            return;
        }

        try
        {
            foreach (var matter in matterId is null ? new Guid?[] { null } : new Guid?[] { null, matterId })
            {
                await _cache.RemoveAsync(
                    tenantId, AgentProfileResolver.ProfileCacheResource, AgentProfileResolver.ProfileCacheId(systemUserId, matter),
                    AgentProfileResolver.ProfileCacheVersion, ct: ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AgentProfileWriter: the profile cache could not be evicted ({ExceptionType}); the change applies within {Ttl} s.",
                ex.GetType().Name, (int)AgentProfileResolver.ProfileCacheTtl.TotalSeconds);
        }
    }

    // =============================================================================================================

    private sealed record Target(Guid SystemUserId, ProfileRow? Row);

    private sealed record ProfileRow(Guid Id, string? Name, Guid? ActiveVersionId, string? RowVersion);

    private sealed record RowLookup(ProfileRow? Row, bool InactiveOnly, string? Fault);

    private sealed record VersionRow(Guid Id, Guid ProfileId, int Number, DateTime? CreatedOn, int? ModelTier, bool Active, string? LayerJson);

    /// <summary>The layer a write stores, or why none can be.</summary>
    internal sealed record Choice(ProfileLayer? Layer, string? Code, string? Detail)
    {
        public static Choice Use(ProfileLayer layer) => new(layer, null, null);

        public static Choice Refuse(string code, string detail) => new(null, code, detail);
    }
}
