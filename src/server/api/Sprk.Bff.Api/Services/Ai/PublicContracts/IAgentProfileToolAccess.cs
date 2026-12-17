using System.Security.Claims;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// =====================================================================================================================
// specialist-legal-agents-contracts-r2 task 011 (spec FR-09, FR-16, NFR-01; ADR-013, ADR-039).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: AgentProfileResolver (Services/Ai/AgentProfiles, task 011) compiles the caller's profile, but it is an AI-internal
//     type, and nothing under Api/Mcp may name Services/Ai outside PublicContracts (the MCP ledger guard, ADR-013). The MCP
//     catalogue (McpToolCatalog) lists tools per area and knows nothing of the caller.
//   Extension: this is the extension, not a second resolver: one narrow member over the existing resolver, in the place ADR-013
//     names (the IPlaybookRunAi / IAnalysisStartAi precedent). It returns the compiled tool list and a refusal code, nothing else,
//     so the MCP host can narrow a tool list without seeing positions, tiers or the gate floor.
//   Cost of doing nothing: the MCP host cannot pre-filter tools/list per caller (FR-16), or must name an AI-internal type
//     (the guard fails the build).
// =====================================================================================================================

/// <summary>
/// The refusal codes of the caller-profile resolution (FR-09). Every one is a refusal: none falls back to a default profile, a
/// shared profile or another caller's profile.
/// </summary>
public static class AgentProfileResolutionCodes
{
    /// <summary>
    /// The signed-in caller could not be mapped to a Dataverse user (no principal, no object id, no active matching user, or the
    /// lookup failed). The profile is chosen by the caller's identity, so with no identity there is no profile.
    /// </summary>
    public const string CallerUnresolved = "CALLER_UNRESOLVED";

    /// <summary>
    /// The signed-in caller is an external user: their Dataverse user is flagged <c>sprk_isexternal</c> (the one externality definition,
    /// <c>CallerExternality.ClassifyCallerAsync</c>; uac-r2 F1). Agent profiles hold the firm's, role's and attorneys' positions and govern the
    /// contract functions: they are internal-only, so an external caller is refused on every profile path (read, write, MCP list and call).
    /// Only a stored <c>true</c> counts; a guest whose flag is false or blank is internal.
    /// </summary>
    public const string CallerExternal = "CALLER_EXTERNAL";

    /// <summary>
    /// No profile is in force for the caller: no activated firm layer. The firm layer is the authority every other layer is checked
    /// against, so a person or matter layer alone is never a profile.
    /// </summary>
    public const string NoProfile = "NO_PROFILE";

    /// <summary>
    /// Profile data exists but cannot be used: a layer body that does not parse, a version that is missing, inactive or another
    /// profile's, a layer set the compiler refuses (incomplete or invalid firm layer, a repeated layer), or a row that is not the
    /// caller's. Fix the data; the caller gets nothing in the meantime.
    /// </summary>
    public const string ProfileInvalid = "PROFILE_INVALID";

    /// <summary>The profile store could not be read (a Dataverse fault). Nothing is assumed about what the caller's profile says.</summary>
    public const string ProfileUnavailable = "PROFILE_UNAVAILABLE";
}

/// <summary>
/// What the signed-in caller's compiled profile allows the MCP host to list: the tool names in force, or a refusal code. Never a
/// profile, a position or a tier.
/// </summary>
public sealed record AgentProfileToolAccessResult
{
    /// <summary>True when a profile was compiled for the caller. A refused result is never resolved and lists no tool.</summary>
    public required bool IsResolved { get; init; }

    /// <summary>
    /// The MCP tool names the caller may see, as the compiled profile states them (ordinal-sorted, never wider than the firm's list).
    /// Empty when refused. A name here that is not in the catalogue is ignored by the host: a profile removes tools, it never adds one.
    /// </summary>
    public IReadOnlyList<string> AllowedTools { get; init; } = [];

    /// <summary>One of <see cref="AgentProfileResolutionCodes"/> when refused; null when resolved.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>A resolved result carrying the compiled tool list.</summary>
    public static AgentProfileToolAccessResult Resolved(IReadOnlyList<string> allowedTools) =>
        new() { IsResolved = true, AllowedTools = allowedTools };

    /// <summary>A refusal. <paramref name="code"/> is one of <see cref="AgentProfileResolutionCodes"/>.</summary>
    public static AgentProfileToolAccessResult Refused(string code) =>
        new() { IsResolved = false, RefusalCode = code };
}

/// <summary>
/// The tools the signed-in caller's compiled agent profile allows (FR-16), for the MCP host's per-caller pre-filter of
/// <c>tools/list</c>. The profile comes from the caller's own token, never from an agent id, an argument or a header (FR-09, ADR-028).
/// </summary>
public interface IAgentProfileToolAccess
{
    /// <summary>
    /// Resolves the profile of <paramref name="caller"/> (firm layer plus the caller's own person layer) and returns its tool list, or a
    /// refusal (<see cref="AgentProfileResolutionCodes"/>). Never throws for a data or identity problem and never returns a default;
    /// only the caller's own cancellation propagates.
    /// </summary>
    Task<AgentProfileToolAccessResult> ResolveToolAccessAsync(ClaimsPrincipal? caller, CancellationToken cancellationToken);
}
