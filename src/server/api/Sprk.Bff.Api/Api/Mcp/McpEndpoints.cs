using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api.Mcp.LegalOperations;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Briefing;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Search;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;

namespace Sprk.Bff.Api.Api.Mcp;

/// <summary>
/// Maps the MCP routes (spaarkeai-mcp-bff-api-r1 FR-01, design §8 B-6, ADR-010): <c>POST /mcp/{area}</c>, one stateless
/// Streamable HTTP endpoint per product area. v1 maps exactly <c>/mcp/legal-operations</c>; "core" is avoided because it means
/// <i>core record</i>. Each route lists only the tools tagged with its area (<see cref="McpToolCatalog"/>), chosen per request in
/// <c>McpModule</c>'s <c>ConfigureSessionOptions</c> from the <see cref="McpAreaMetadata"/> stamped here (Phase 0 T13, notes/phase0-results.md).
/// </summary>
/// <remarks>
/// <para><b>Chain, outermost first.</b> <c>.RequireAuthorization()</c> on the default workforce scheme (ADR-028); then
/// <see cref="McpConnectorTokenFilter"/>, which refuses with 401 every token that is not an ADR-028 A10 caller (CIAM, A9 home
/// directory, Copilot audience, app-only) before the transport runs (per-tool <c>[Authorize]</c> policies are checked inside the
/// transport by the SDK's authorization filters, <see cref="McpToolAuthorization"/>); then <see cref="McpOriginCheckFilter"/>
/// (ISS-007: Host/Origin validation per the MCP transport rules; <c>Mcp:OriginCheck:Mode</c> LogOnly or Enforce; after auth, so an
/// unauthenticated caller still gets 401); the <c>mcp</c> rate-limit policy per caller (ADR-016); a 256 KiB request-body limit (ADR-001;
/// a Decision review is a few KB); response buffering off (the transport may answer with an SSE stream; SDK 2.3.1 also does this
/// itself, and the route does not rely on that); then <see cref="McpEnabledFilter"/> (ADR-032 kill switch, after authorization: a
/// switched-off server still answers an anonymous caller 401).</para>
/// <para>The route is mapped unconditionally; its SDK services are registered unconditionally (ADR-032).</para>
/// </remarks>
public static class McpEndpoints
{
    /// <summary>The v1 route. A new area adds its own <c>MapMcp</c> statement here and its own constant; tools find their route by attribute.</summary>
    public const string LegalOperationsRoute = "/mcp/legal-operations";

    /// <summary>The area segment of <see cref="LegalOperationsRoute"/> and the value tools put in <see cref="McpAreaAttribute"/>.</summary>
    public const string LegalOperationsArea = "legal-operations";

    /// <summary>
    /// The request-body ceiling on every MCP route: 256 KiB. The largest legitimate request is a Decision review (a few KB of
    /// parameters); the rest are small JSON-RPC envelopes. Enforced by Kestrel through <see cref="RequestSizeLimitAttribute"/> metadata.
    /// </summary>
    public const int MaxRequestBodyBytes = 256 * 1024;


    public static void MapMcpEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Build the catalog now, not on the first request: with Mcp:Enabled true this runs McpToolAuthorization.ValidateTool on
        // every tool, so a tool that breaks the per-tool rule stops startup. Switched off, it is the null catalog (validates nothing).
        _ = app.Services.GetRequiredService<McpToolCatalog>();

        // One startup warning when the server is on but this build carries no widget (a local or CI build that skipped the widget build):
        // tools/call still works, but resources/read answers an error and Copilot shows no decisions widget.
        var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(McpEndpoints).FullName!);
        var mcpEnabled = app.Services.GetRequiredService<IOptions<McpOptions>>().Value.Enabled;
        WarnIfWidgetMissing(startupLogger, mcpEnabled, DecisionsWidgetResource.IsEmbedded);
        WarnIfWidgetMissing(startupLogger, mcpEnabled, BriefingWidgetResource.IsEmbedded, "briefing", BriefingWidgetResource.Uri, "spaarke-briefing");
        WarnIfWidgetMissing(startupLogger, mcpEnabled, SearchResultsWidgetResource.IsEmbedded, "search-results", SearchResultsWidgetResource.Uri, "spaarke-search-results");
        WarnIfWidgetMissing(startupLogger, mcpEnabled, PlaybookRunWidgetResource.IsEmbedded, "playbook-run", PlaybookRunWidgetResource.Uri, "spaarke-playbook-run");
        WarnIfWidgetMissing(startupLogger, mcpEnabled, EmailComposeWidgetResource.IsEmbedded, "email-compose", EmailComposeWidgetResource.Uri, "spaarke-email-compose");

        // One startup warning per Mcp:OriginCheck setting that weakens the Host/Origin check (ISS-007: unknown Mode; Enforce with no allowed host).
        McpOriginCheckFilter.WarnIfMisconfigured(startupLogger, app.Configuration, mcpEnabled);

        // The policy name is a literal on purpose: the health-probe policy guard (RouteAuthorizationGuardTests) reads only string literals.
        // Keep it equal to RateLimitingModule.McpPolicyName.
        app.MapMcp(LegalOperationsRoute)
            .RequireAuthorization()
            .RequireMcpConnectorToken()
            .RequireMcpOriginCheck()
            .RequireRateLimiting("mcp")
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBodyBytes))
            .WithMetadata(new McpAreaMetadata(LegalOperationsArea))
            .AddEndpointFilter(DisableResponseBufferingAsync)
            .RequireMcpEnabled();
    }

    /// <summary>One Warning when the server is enabled but this build embeds no widget (<paramref name="embedded"/> false); nothing otherwise.</summary>
    internal static void WarnIfWidgetMissing(ILogger logger, bool enabled, bool embedded) =>
        WarnIfWidgetMissing(logger, enabled, embedded, "decisions", DecisionsWidgetResource.Uri, "spaarke-decisions");

    /// <summary>The same warning for any widget: its short <paramref name="widget"/> name, resource URI and source folder under <c>src/client/widgets/</c>.</summary>
    internal static void WarnIfWidgetMissing(ILogger logger, bool enabled, bool embedded, string widget, string resourceUri, string folder)
    {
        if (enabled && !embedded)
        {
            logger.LogWarning(
                "Mcp:Enabled is true but the {Widget} widget is not embedded in this build ({Resource}); resources/read will fail and hosts will show no widget. "
                + "Build src/client/widgets/{Folder} before publishing the BFF.",
                widget, resourceUri, folder);
        }
    }

    // Same call WorkspaceMatterEndpoints.cs:196-200 makes for its streamed response: the transport may answer with an SSE stream.
    private static async ValueTask<object?> DisableResponseBufferingAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        return await next(context);
    }
}

/// <summary>
/// The kill-switch filter (ADR-032 P3, ADR-018): with <c>Mcp:Enabled</c> false the route answers 503 "Feature Disabled"
/// ProblemDetails (<c>errorCode</c> <see cref="NullMcpToolCatalog.ErrorCode"/>) and the transport, and so every tool, never runs.
/// Runs after <c>RequireAuthorization()</c>; the switch never replaces authorization.
/// </summary>
public sealed class McpEnabledFilter(McpToolCatalog catalog) : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            catalog.EnsureEnabled();
        }
        catch (FeatureDisabledException ex)
        {
            return ValueTask.FromResult<object?>(ex.AsFeatureDisabled503());
        }

        return next(context);
    }
}

/// <summary>Route-builder extension that applies <see cref="McpEnabledFilter"/> (the shape of <c>RequireEbillingEnabled</c>).</summary>
public static class McpEnabledFilterExtensions
{
    /// <summary>Makes the route return 503 <c>mcp.disabled</c> when <c>Mcp:Enabled</c> is false. Chain it AFTER the route's authorization.</summary>
    public static TBuilder RequireMcpEnabled<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter<TBuilder, McpEnabledFilter>();
    }
}
