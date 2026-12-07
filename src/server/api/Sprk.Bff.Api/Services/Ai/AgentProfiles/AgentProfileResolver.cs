using System.Security.Claims;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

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

    /// <summary>One of <see cref="AgentProfileResolutionCodes"/>; null when resolved.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>An identifier-only explanation of a refusal (a reason id or row ids, never content); null when resolved.</summary>
    public string? Detail { get; init; }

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
/// <see cref="AgentProfileResolutionCodes.NoProfile"/> when no firm layer is in force (a Person or Matter layer alone is not a
/// profile, and a caller with only the firm layer gets the firm's profile: the firm baseline is every caller's);
/// <see cref="AgentProfileResolutionCodes.ProfileInvalid"/> when data exists that cannot be used (a body that does not parse, a body whose
/// <c>layer</c> is not the row's, an unusable row, a layer set the compiler refuses);
/// <see cref="AgentProfileResolutionCodes.ProfileUnavailable"/> when the store cannot be read. None falls back to a default and none
/// reads another caller's rows.</para>
/// <para><b>Layer authority.</b> A layer's kind is the row's <c>sprk_layer</c>. A body that states a different <c>layer</c> is refused, so a
/// Person row cannot present itself as the firm's.</para>
/// <para>Scoped, because <see cref="ICallerSystemUserResolver"/> is. Stateless otherwise; nothing is cached, so a profile change or
/// rollback is in force on the next call.</para>
/// </remarks>
public sealed class AgentProfileResolver : IAgentProfileToolAccess
{
    private readonly ICallerSystemUserResolver _callers;
    private readonly AgentProfileStore _store;
    private readonly AgentProfileCompiler _compiler;
    private readonly ILogger<AgentProfileResolver> _logger;

    public AgentProfileResolver(
        ICallerSystemUserResolver callers,
        AgentProfileStore store,
        AgentProfileCompiler compiler,
        ILogger<AgentProfileResolver> logger)
    {
        _callers = callers ?? throw new ArgumentNullException(nameof(callers));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Resolves <paramref name="caller"/>'s profile: the firm layer, the caller's own person layer and, when
    /// <paramref name="matterId"/> is given, that matter's layer. Never throws for a data or identity problem; only the caller's own
    /// cancellation propagates.
    /// </summary>
    /// <param name="caller">The signed-in principal of the request.</param>
    /// <param name="matterId">The matter the run is about, or null. The caller must already be known to be allowed to read it (FR-11);
    /// the resolver does not check matter access.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<AgentProfileResolution> ResolveAsync(ClaimsPrincipal? caller, Guid? matterId, CancellationToken ct)
    {
        // ---- 1. Who. The only input that selects a profile is the token's user. -------------------------------------------
        var identity = await _callers.ResolveAsync(caller, ct).ConfigureAwait(false);
        if (!identity.IsResolved || !Guid.TryParse(identity.SystemUserId, out var systemUserId) || systemUserId == Guid.Empty)
        {
            return Refuse(AgentProfileResolutionCodes.CallerUnresolved, identity.UnresolvedReason ?? "no-systemuser");
        }

        if (matterId == Guid.Empty)
        {
            return Refuse(AgentProfileResolutionCodes.ProfileInvalid, "matter-id-empty");
        }

        // ---- 2. The caller's rows. ------------------------------------------------------------------------------------------
        StoredProfileLayers stored;
        try
        {
            stored = await _store.ReadLayersAsync(systemUserId, matterId, ct).ConfigureAwait(false);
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

        return new AgentProfileResolution
        {
            Profile = compiled.Profile,
            Versions = stored.Layers
                .Select(l => new AgentProfileLayerVersion(l.Kind, l.ProfileId, l.VersionId, l.VersionNumber))
                .ToList(),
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

    private AgentProfileResolution Refuse(string code, string detail)
    {
        _logger.LogInformation("AgentProfileResolver: refused with {RefusalCode} ({Detail}).", code, detail);
        return AgentProfileResolution.Refused(code, detail);
    }

    /// <summary>A layer body, or null when it does not parse into a layer (never throws).</summary>
    private static ProfileLayer? TryParse(string json)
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
