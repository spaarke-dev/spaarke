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
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// Agent profile writer (specialist-legal-agents-contracts-r2 task 030 · FR-15, FR-26, NFR-01; ADR-002, ADR-015, ADR-019).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: AgentProfileStore reads the caller's layer rows (task 011) and AgentProfileCompiler compiles and ratchet-checks layers (task 003);
//     nothing writes sprk_agentprofile or sprk_agentprofileversion, and the tables give users no Create or Write privilege (docs/data-model).
//   Extension: it is the one write path and adds no second compiler, ratchet or caller resolver. It validates the layer body against the schema's
//     shape, calls AgentProfileCompiler.Compile over the layers above the one being written, and refuses the write when the compiler reports
//     a violation attributed to the new layer. The caller comes from the resolver's own caller step (ICallerSystemUserResolver, then
//     CallerExternality: internal users only, uac-r2 F1). Its reads reuse the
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
//   - Nothing in a log: ids and counts only (ADR-015). A refusal names kinds and ids (topic id and side, tool, tier), never position text; the one place text comes back is an import'"'"'s unmapped lines, returned to the author who sent them and neither logged nor stored.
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

    /// <summary>What the ratchet refused in the new layer (only with <see cref="AgentProfileWriteCodes.RatchetRefused"/>). Ids only (kind, layer, topic id and side), never position text.</summary>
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
/// <param name="Versions">The newest <see cref="AgentProfileWriter.MaxListedVersions"/> stored versions, newest first, plus the version in force when it is older.</param>
/// <param name="VersionsTruncated">True when older versions exist that are not listed.</param>
/// <param name="Editable">True when the caller may write this layer: always for the person layer; for the matter layer only with Write on the matter (set by the route, never by the writer).</param>
public sealed record AgentProfileEditableLayer(
    ProfileLayerKind Layer, Guid? ProfileId, int? ActiveVersionNumber, IReadOnlyList<AgentProfileVersionSummary> Versions,
    bool VersionsTruncated = false, bool Editable = true);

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
/// <para><b>Cache.</b> A write moves the author's write generation, which is part of every key <see cref="AgentProfileResolver"/> caches that user's layer rows under (no matter and every matter), so the author's next
/// run sees it. Other attorneys on the same matter see a matter-layer change when their cached rows expire (<see cref="AgentProfileResolver.ProfileCacheTtl"/>).</para>
/// <para><b>Compiled JSON of a matter version.</b> The <c>sprk_compiledjson</c> and <c>sprk_modeltier</c> stored with a matter version are the compile of the firm layer plus that matter layer
/// only (a matter layer is shared, so it is compiled without anyone's role or person layer); they are not what any one attorney runs with. The same holds for a person version: firm, the author's role,
/// then the person layer, as the layers stood when it was written. <c>sprk_ratchetresult</c> records the compile's violations by kind, layer and id (those of the layers above; the new layer has none).</para>
/// <para><b>Known limits</b> (K3): a matter layer is checked against the firm layer only, so a matter layer can state something a particular attorney's own tighter role or person layer overrides at run time (the compile at run time applies every layer; nothing loosens); a stored version is never re-checked when the firm layer changes later (a rollback and the next write are, against the layers in force then); versions are append-only and are never pruned here.</para>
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

    /// <summary>The row's version stamp attribute; read first, with <see cref="Entity.RowVersion"/> as the fallback (the same reading as DirectMessageOwnerStep.VersionOf, #2919).</summary>
    private const string VersionStampColumn = "versionnumber";

    /// <summary>The store's fault kinds that mean "this row's current version cannot be used" (the only faults a write that replaces that version ignores).</summary>
    private static readonly HashSet<string> OwnVersionFaultKinds = new(StringComparer.Ordinal)
    {
        "version-missing", "version-not-active", "version-not-this-profiles", "layer-json-empty",
    };

    /// <summary>
    /// True for a store fault of exactly one of <see cref="OwnVersionFaultKinds"/> that names the caller's own row (<c>kind:{id}</c>). Exact matching on the
    /// kind and the id: any other fault about that row (a role link that points at itself, a row that is not theirs) still refuses.
    /// </summary>
    internal static bool IsOwnVersionFault(string fault, Guid? ownRowId)
    {
        if (ownRowId is not { } own)
        {
            return false;
        }

        var colon = fault.IndexOf(':', StringComparison.Ordinal);
        return colon > 0
            && OwnVersionFaultKinds.Contains(fault[..colon])
            && string.Equals(fault[(colon + 1)..], own.ToString("D"), StringComparison.Ordinal);
    }

    /// <summary>The most versions <see cref="ListEditableAsync"/> returns per layer, newest first. Older ones are not listed (the result says so); the version in force always is.</summary>
    internal const int MaxListedVersions = 50;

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
    private readonly ISystemUserIdentityResolver _identities;
    private readonly ITenantCache _cache;
    private readonly ILogger<AgentProfileWriter> _logger;

    public AgentProfileWriter(
        IDataverseService dataverse,
        AgentProfileStore store,
        AgentProfileCompiler compiler,
        ICallerSystemUserResolver callers,
        ISystemUserIdentityResolver identities,
        ITenantCache cache,
        ILogger<AgentProfileWriter> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
        _callers = callers ?? throw new ArgumentNullException(nameof(callers));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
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
        ClaimsPrincipal? caller, ProfileLayerKind kind, Guid? matterId, Guid versionId, CancellationToken ct, int? baseVersion = null) =>
        ExecuteAsync(caller, kind, matterId, "rollback", baseVersion, async (target, token) =>
        {
            if (versionId == Guid.Empty || target.Row is null)
            {
                return Choice.Refuse(AgentProfileWriteCodes.VersionNotFound, "version-not-found");
            }

            var version = await ReadVersionByIdAsync(versionId, withBody: true, token).ConfigureAwait(false);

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
    public async Task<AgentProfileWriteResult> ImportAsync(ClaimsPrincipal? caller, string? markdown, string? side, CancellationToken ct, int? baseVersion = null)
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

        var result = await ExecuteAsync(caller, ProfileLayerKind.Person, null, "import", baseVersion, async (target, token) =>
        {
            var current = new ProfileLayer { Kind = ProfileLayerKind.Person };
            if (target.Row?.ActiveVersionId is { } activeId)
            {
                var active = await ReadVersionByIdAsync(activeId, withBody: true, token).ConfigureAwait(false);
                var parsed = active is not null && active.Active && active.ProfileId == target.Row.Id && active.LayerJson is { } json ? AgentProfileResolver.TryParse(json) : null;
                // A current version that cannot be used (missing, inactive, another row's, a body that does not parse) is not merged into: the import
                // replaces it, so it never locks the author out (K4). The compiler would not have used it either.
                if (parsed is not null && parsed.Kind == ProfileLayerKind.Person)
                {
                    current = parsed;
                }
            }

            var merged = (current.Positions ?? []).ToList();
            foreach (var imported in import.Positions)
            {
                var at = merged.FindIndex(p => p is not null
                    && string.Equals(p.TopicId, imported.TopicId, StringComparison.Ordinal)
                    && string.Equals(p.Side, imported.Side, StringComparison.Ordinal));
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
        try
        {
            foreach (var kind in matterId is null ? new[] { ProfileLayerKind.Person } : new[] { ProfileLayerKind.Person, ProfileLayerKind.Matter })
            {
                var lookup = await FindRowAsync(kind, systemUserId, kind == ProfileLayerKind.Matter ? matterId : null, ct).ConfigureAwait(false);
                if (lookup.Fault is not null)
                {
                    return new AgentProfileEditableResult { RefusalCode = AgentProfileResolutionCodes.ProfileInvalid, Detail = lookup.Fault };
                }

                // No row, or an inactive one: nothing to list and nothing to roll back from.
                var row = lookup.Row;
                if (row is null)
                {
                    layers.Add(new AgentProfileEditableLayer(kind, null, null, []));
                    continue;
                }

                // Newest first, capped: one more than the cap is asked for so the result can say it was cut.
                var recent = await ReadRecentVersionsAsync(row.Id, MaxListedVersions + 1, ct).ConfigureAwait(false);
                var truncated = recent.Count > MaxListedVersions;
                var listed = recent.Take(MaxListedVersions).ToList();

                // The version in force is always shown, even when it is older than the cap.
                VersionRow? active = null;
                if (row.ActiveVersionId is { } activeId)
                {
                    active = listed.FirstOrDefault(v => v.Id == activeId)
                        ?? await ReadVersionByIdAsync(activeId, withBody: false, ct).ConfigureAwait(false);
                    if (active is not null && active.ProfileId == row.Id && listed.All(v => v.Id != active.Id))
                    {
                        listed.Add(active);
                        listed = listed.OrderByDescending(v => v.Number).ToList();
                    }
                    else if (active is not null && active.ProfileId != row.Id)
                    {
                        return new AgentProfileEditableResult { RefusalCode = AgentProfileResolutionCodes.ProfileInvalid, Detail = $"version-not-this-profiles:{row.Id}" };
                    }
                }

                layers.Add(new AgentProfileEditableLayer(
                    kind,
                    row.Id,
                    active?.Number,
                    listed.Select(v => new AgentProfileVersionSummary(
                        v.Id, v.Number, v.Id == row.ActiveVersionId, v.CreatedOn, ModelTierName(v.ModelTier))).ToList(),
                    truncated));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("AgentProfileWriter: the profile rows could not be listed ({ExceptionType}).", ex.GetType().Name);
            return new AgentProfileEditableResult { RefusalCode = AgentProfileResolutionCodes.ProfileUnavailable, Detail = "store-read-failed" };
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

        // ---- 2. Who. The only input that selects whose person layer is written is the token's user, and only an internal user writes ----
        //         (uac-r2 F1: the resolver's caller step, the one externality definition; external is CALLER_EXTERNAL, a fault PROFILE_UNAVAILABLE).
        var who = await AgentProfileResolver.ClassifyProfileCallerAsync(caller, _callers, _identities, _logger, ct).ConfigureAwait(false);
        if (who.RefusalCode is not null)
        {
            return Refuse(who.RefusalCode, who.Detail!);
        }

        var systemUserId = who.SystemUserId;

        // ---- 3. The rows being written: the target layer's row, and the caller's own person row (whose faults are not this write's, K4). ----
        RowLookup lookup;
        RowLookup personLookup;
        StoredProfileLayers stored;
        try
        {
            lookup = await FindRowAsync(kind, systemUserId, matterId, ct).ConfigureAwait(false);
            personLookup = kind == ProfileLayerKind.Person
                ? lookup
                : await FindRowAsync(ProfileLayerKind.Person, systemUserId, null, ct).ConfigureAwait(false);
            stored = await _store.ReadLayersAsync(systemUserId, matterId: null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("AgentProfileWriter: the profile rows could not be read ({ExceptionType}); nothing was written.", ex.GetType().Name);
            return Refuse(AgentProfileResolutionCodes.ProfileUnavailable, "store-read-failed");
        }

        // A fault on the caller's own person row (a missing, inactive or empty CURRENT version) must not lock the author out of the
        // write that replaces it: for a person write that row is the one being replaced, and a matter write does not compile it at all.
        // A fault on anything else (the firm, a role, a row that is not theirs) still refuses.
        var ownRowId = personLookup.Row?.Id;
        var blocking = stored.Faults.Where(f => !IsOwnVersionFault(f, ownRowId)).ToList();
        if (blocking.Count > 0)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, string.Join(";", blocking));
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

        // ---- 4. The layer to write. ------------------------------------------------------------------------------------------------
        if (lookup.Fault is not null)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, lookup.Fault);
        }

        if (lookup.InactiveOnly)
        {
            return Refuse(AgentProfileWriteCodes.ProfileInactive, "profile-row-inactive");
        }

        // The write is conditional on the row's version (the only thing that stops two writers from the same state both succeeding). A row
        // that comes back without one cannot be written safely: refuse rather than write unconditionally (K1).
        if (lookup.Row is not null && string.IsNullOrEmpty(lookup.Row.RowVersion))
        {
            return Refuse(AgentProfileWriteCodes.WriteOutcomeUnknown, "profile-row-version-missing");
        }

        var target = new Target(systemUserId, lookup.Row);
        Choice choice;
        int highestNumber = 0;
        int inForce = 0;
        try
        {
            choice = await chooseLayer(target, ct).ConfigureAwait(false);

            // ---- 5. The version the author edited from, and the next number: two small reads, never a page of every version. ------------
            if (lookup.Row is not null)
            {
                highestNumber = await TopVersionNumberAsync(lookup.Row.Id, ct).ConfigureAwait(false);
                if (baseVersion is not null && lookup.Row.ActiveVersionId is { } activeId)
                {
                    var active = await ReadVersionByIdAsync(activeId, withBody: false, ct).ConfigureAwait(false);
                    inForce = active is not null && active.ProfileId == lookup.Row.Id ? active.Number : 0;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("AgentProfileWriter: the profile versions could not be read ({ExceptionType}); nothing was written.", ex.GetType().Name);
            return Refuse(AgentProfileResolutionCodes.ProfileUnavailable, "store-read-failed");
        }

        if (choice.Layer is null)
        {
            return Refuse(choice.Code!, choice.Detail!);
        }

        var next = choice.Layer;

        if (baseVersion is { } based && based != inForce)
        {
            return Refuse(AgentProfileWriteCodes.VersionConflict, $"layer-is-at-version-{inForce}");
        }

        var nextNumber = highestNumber + 1;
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
                    new
                    {
                        result = "passed", // nothing the new layer states was refused; a refused write is never stored
                        violations = compiled.Violations.Select(v => new { kind = v.Kind, layer = v.Layer, subject = v.Subject }).ToList(), // ids only, never text: what the layers ABOVE still carry
                        overrides = profile.Overrides,
                        compiler = AgentProfileCompiler.CompilerVersion,
                    },
                    StoredJson),
                [ModelTierColumn] = new OptionSetValue((int)profile.DefaultModelTier),
            },
        });

        var move = new Entity(AgentProfileStore.ProfileEntity, profileId)
        {
            [AgentProfileStore.ActiveVersionColumn] = new EntityReference(AgentProfileStore.VersionEntity, versionId),
        };

        // An existing row is moved only if it is still at the version read (its row version was checked above: it is never absent here). A new
        // row is created in this same transaction at its deterministic id, so a second first write fails on the primary key.
        var concurrency = ConcurrencyBehavior.Default;
        if (lookup.Row is { } existing)
        {
            move.RowVersion = existing.RowVersion;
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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // the caller's own cancellation still cancels
        }
        catch (Exception ex)
        {
            // A timeout or a cancelled call that was not the caller's (TaskCanceledException from the HTTP client, a TimeoutException, a
            // dropped connection) can land after the commit: the outcome is not known.
            _logger.LogWarning(
                "AgentProfileWriter: the {Layer} write did not answer ({ExceptionType}); the outcome is not known.",
                AgentProfileCompiler.LayerName(kind), ex.GetType().Name);
            return Refuse(AgentProfileWriteCodes.WriteOutcomeUnknown, "write-outcome-unknown");
        }

        _logger.LogInformation(
            "AgentProfileWriter: {Source} wrote {Layer} version {VersionNumber} (profile {ProfileId}, version {VersionId}, {PositionCount} positions).",
            source, AgentProfileCompiler.LayerName(kind), nextNumber, profileId, versionId, next.Positions?.Count ?? 0);

        await EvictAsync(caller, systemUserId, ct).ConfigureAwait(false);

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
                NameColumn, AgentProfileStore.LayerColumn, AgentProfileStore.OwnerUserColumn, AgentProfileStore.MatterColumn, VersionStampColumn,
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
                    VersionOf(row)?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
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

    private static readonly string[] VersionColumns =
    [
        AgentProfileStore.VersionProfileColumn, VersionNumberColumn, ModelTierColumn, CreatedOnColumn, AgentProfileStore.StateColumn,
    ];

    /// <summary>One version by its id (a single row, no paging), or null. The body only when asked. The caller checks that it belongs to the row it expects.</summary>
    private async Task<VersionRow?> ReadVersionByIdAsync(Guid versionId, bool withBody, CancellationToken ct)
    {
        var columns = withBody ? [.. VersionColumns, AgentProfileStore.LayerJsonColumn] : VersionColumns;
        var query = new QueryExpression(AgentProfileStore.VersionEntity) { ColumnSet = new ColumnSet(columns), NoLock = true, TopCount = 1 };
        query.Criteria.AddCondition(AgentProfileStore.VersionIdColumn, ConditionOperator.Equal, versionId);

        var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return ToVersionRows(result, withBody).FirstOrDefault(v => v.Id == versionId);
    }

    /// <summary>
    /// The newest versions of one profile row, newest first, at most <paramref name="count"/>: an ordered query with a top count, so the answer
    /// does not depend on the order or size of the page Dataverse would return for an unordered read.
    /// </summary>
    private async Task<IReadOnlyList<VersionRow>> ReadRecentVersionsAsync(Guid profileId, int count, CancellationToken ct)
    {
        var query = new QueryExpression(AgentProfileStore.VersionEntity) { ColumnSet = new ColumnSet(VersionColumns), NoLock = true, TopCount = count };
        query.Criteria.AddCondition(AgentProfileStore.VersionProfileColumn, ConditionOperator.Equal, profileId);
        query.Orders.Add(new OrderExpression(VersionNumberColumn, OrderType.Descending));

        var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return ToVersionRows(result, withBody: false)
            .Where(v => v.ProfileId == profileId)
            .OrderByDescending(v => v.Number)
            .Take(count)
            .ToList();
    }

    /// <summary>The highest version number the row has (0 when it has none): one ordered row, never a scan of every version.</summary>
    private async Task<int> TopVersionNumberAsync(Guid profileId, CancellationToken ct) =>
        (await ReadRecentVersionsAsync(profileId, 1, ct).ConfigureAwait(false)).FirstOrDefault()?.Number ?? 0;

    private static IEnumerable<VersionRow> ToVersionRows(EntityCollection? result, bool withBody) =>
        ((IEnumerable<Entity>?)result?.Entities ?? Array.Empty<Entity>())
            .Where(e => e.GetAttributeValue<EntityReference>(AgentProfileStore.VersionProfileColumn) is not null)
            .Select(e => new VersionRow(
                e.Id,
                e.GetAttributeValue<EntityReference>(AgentProfileStore.VersionProfileColumn)!.Id,
                e.GetAttributeValue<int?>(VersionNumberColumn) ?? 0,
                e.GetAttributeValue<DateTime?>(CreatedOnColumn),
                e.GetAttributeValue<OptionSetValue>(ModelTierColumn)?.Value,
                e.GetAttributeValue<OptionSetValue>(AgentProfileStore.StateColumn)?.Value == AgentProfileStore.ActiveState,
                withBody ? e.GetAttributeValue<string>(AgentProfileStore.LayerJsonColumn) : null));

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

    /// <summary>
    /// The version a row was read at: the <c>versionnumber</c> attribute when the read carries it, else <see cref="Entity.RowVersion"/> (the ServiceClient
    /// returns it on some reads only). Null when neither is there, which refuses the write. A copy of <c>DirectMessageOwnerStep.VersionOf</c> (#2919).
    /// </summary>
    private static long? VersionOf(Entity row) =>
        row.GetAttributeValue<long?>(VersionStampColumn)
        ?? (long.TryParse(row.RowVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
            ? version
            : null);

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>
    /// Moves the author's write generation, so every layer-row entry cached for them before the write (no matter and every matter) is never read
    /// again (<see cref="AgentProfileResolver"/> puts the generation in its cache keys). A failure is logged: the change then applies when the
    /// cached entries expire, within <see cref="AgentProfileResolver.ProfileCacheTtl"/>.
    /// </summary>
    private async Task EvictAsync(ClaimsPrincipal? caller, Guid systemUserId, CancellationToken ct)
    {
        var tenantId = TenantResolution.ResolveTenantId(caller);
        if (tenantId is null)
        {
            return;
        }

        try
        {
            await _cache.SetAsync(
                tenantId, AgentProfileResolver.ProfileGenerationResource, systemUserId.ToString("D"), AgentProfileResolver.ProfileCacheVersion,
                Guid.NewGuid().ToString("N"), AgentProfileResolver.ProfileGenerationTtl, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AgentProfileWriter: the profile cache generation could not be moved ({ExceptionType}); the change applies within {Ttl} s.",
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
