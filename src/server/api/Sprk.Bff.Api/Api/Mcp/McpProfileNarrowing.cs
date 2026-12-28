using ModelContextProtocol.Server;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Mcp;

// =====================================================================================================================
// specialist-legal-agents-contracts-r2 task 011 (spec FR-16, FR-09, NFR-01; ADR-039, ADR-013).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: McpToolCatalog.ToolsFor(area) (the area's tools, the same for every caller) and the SDK's AddAuthorizationFilters (hides
//     a tool whose [Authorize] policy the caller fails). Neither can hide a tool by what the caller's agent profile allows.
//   Extension: it is a filter on the catalogue's own list at the seam the design names (McpModule.ConfigureSessionOptions, which runs on
//     every request in stateless mode), not a second catalogue or route. The catalogue gains one attribute and one read-only predicate;
//     nothing it lists or validates changes.
//   Cost of doing nothing: every caller sees every contracts function whatever the firm's profile excludes (FR-16 fails), and a caller
//     with no resolvable profile would still see the functions that need one (FR-09 fails).
// =====================================================================================================================

/// <summary>
/// Marks a tool whose visibility the signed-in caller's agent profile governs (FR-16): it is listed to a caller only when the caller's
/// compiled profile names it in <c>allowedTools</c>. A caller with no resolvable profile (<c>CALLER_UNRESOLVED</c>, <c>NO_PROFILE</c>,
/// <c>PROFILE_INVALID</c>, <c>PROFILE_UNAVAILABLE</c>) sees none of these tools and cannot call them: fail closed.
/// </summary>
/// <remarks>
/// Put it on the <see cref="McpToolDefinition"/> class of a tool that runs a profile-governed function (the contracts review functions).
/// A tool without it is listed exactly as before: a profile never hides it and never adds it. The attribute only ever removes a tool from
/// a list; it adds nothing to the catalogue.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class McpProfileGovernedAttribute : Attribute;

/// <summary>
/// The per-caller pre-filter of an area's tool list (FR-16, ADR-039): a deterministic subtraction from the catalogue's list that never
/// widens. Only tools marked <see cref="McpProfileGovernedAttribute"/> are subject to it; the profile comes from the signed-in caller
/// through <see cref="IAgentProfileToolAccess"/> (FR-09), never from an argument, a header or an agent id.
/// </summary>
internal static class McpProfileNarrowing
{
    /// <summary>
    /// Narrows <paramref name="tools"/> (the catalogue's list for the request's area) for the request's caller. When no tool in the list
    /// is profile-governed, returns the list unchanged without resolving anything.
    /// </summary>
    public static async ValueTask<IReadOnlyList<McpServerTool>> NarrowAsync(
        IReadOnlyList<McpServerTool> tools, McpToolCatalog catalog, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(http);

        var governed = tools.Where(catalog.IsProfileGoverned).Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);
        if (governed.Count == 0)
        {
            return tools;
        }

        var logger = http.RequestServices.GetService<ILogger<McpToolCatalog>>();
        AgentProfileToolAccessResult access;
        try
        {
            var service = http.RequestServices.GetService<IAgentProfileToolAccess>();
            access = service is null
                ? AgentProfileToolAccessResult.Refused(AgentProfileResolutionCodes.ProfileUnavailable)
                : await service.ResolveToolAccessAsync(http.User, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Only the request's own cancellation propagates; any other cancellation (a timeout) is a refusal below, never a wider list.
            throw;
        }
        catch (Exception ex)
        {
            // The resolver reports its own failures as refusals; anything else is still a refusal here, never a wider list.
            logger?.LogWarning(
                "MCP profile narrowing: resolving the caller's profile threw {ExceptionType}; profile-governed tools are hidden. Correlation {CorrelationId}.",
                ex.GetType().Name, http.TraceIdentifier);
            access = AgentProfileToolAccessResult.Refused(AgentProfileResolutionCodes.ProfileUnavailable);
        }

        var narrowed = Narrow(tools, governed, access);
        if (!access.IsResolved)
        {
            // Debug, not Information: this fires on every request of every caller without a profile (mcp-r2 review, 2026-12-07).
            // The exception path above stays Warning.
            logger?.LogDebug(
                "MCP profile narrowing: {Hidden} profile-governed tool(s) hidden, caller refused with {RefusalCode}. Correlation {CorrelationId}.",
                governed.Count, access.RefusalCode, http.TraceIdentifier);
        }

        return narrowed;
    }

    /// <summary>
    /// The pure rule. A tool is kept when it is not profile-governed, or when the access is resolved and names it. The result is always a
    /// subsequence of <paramref name="tools"/>: it holds nothing the catalogue did not list, and a name in
    /// <see cref="AgentProfileToolAccessResult.AllowedTools"/> that matches no listed tool is ignored.
    /// </summary>
    internal static IReadOnlyList<McpServerTool> Narrow(
        IReadOnlyList<McpServerTool> tools, IReadOnlySet<string> governed, AgentProfileToolAccessResult access)
    {
        var allowed = access.IsResolved
            ? new HashSet<string>(access.AllowedTools ?? [], StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        return tools
            .Where(t => !governed.Contains(t.ProtocolTool.Name) || allowed.Contains(t.ProtocolTool.Name))
            .ToArray();
    }
}
