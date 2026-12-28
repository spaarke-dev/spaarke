using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// Endpoint for resolving analysis-scoped SprkChat context.
///
/// Provides <c>GET /api/ai/chat/context-mappings/analysis/{analysisId:guid}</c> which
/// returns the full <see cref="AnalysisChatContextResponse"/> for the given <c>sprk_analysis</c> record.
///
/// Used by the AnalysisWorkspace Code Page to populate QuickActionChips, the
/// slash command menu, and the initial playbook selection when SprkChat is
/// opened alongside an analysis.
///
/// Follows ADR-001 (Minimal API) and ADR-008 (endpoint filters for authorization): the route carries the
/// same analysis-read rule as <c>GET /api/ai/analysis/{analysisId:guid}</c>
/// (<see cref="AnalysisAuthorizationFilterExtensions.AddAnalysisRecordAuthorizationFilter{TBuilder}"/>), which also
/// applies the external document withholding. A refused, unknown or unresolvable analysis answers the uniform 404.
/// Caching is handled by <see cref="AnalysisChatContextResolver"/> (ADR-009 — Redis-first,
/// 30-minute absolute TTL; keyed by tenant, analysis id and host entity type), and is consulted only after the
/// read rule allowed the caller.
/// </summary>
public static class AnalysisChatContextEndpoints
{
    /// <summary>
    /// Registers the analysis chat context endpoint on the provided route builder.
    /// Called from <see cref="Sprk.Bff.Api.Infrastructure.DI.EndpointMappingExtensions"/>:
    /// <c>app.MapAnalysisChatContextEndpoints();</c>
    /// </summary>
    public static IEndpointRouteBuilder MapAnalysisChatContextEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai/chat")
            .RequireAuthorization()
            .WithTags("AI", "Chat");

        // GET /api/ai/chat/context-mappings/analysis/{analysisId:guid}
        // GitHub #4309: the analysis-read rule of GET /api/ai/analysis/{analysisId:guid} (then the external document
        // withholding), with one uniform 404 for refused and unknown ids, before the resolver or its cache is consulted.
        group.MapGet("/context-mappings/analysis/{analysisId:guid}", GetAnalysisChatContextAsync)
            .AddAnalysisRecordAuthorizationFilter()
            .RequireRateLimiting("ai-context")
            .WithName("GetAnalysisChatContext")
            .WithSummary("Resolve analysis-scoped SprkChat context")
            .WithDescription(
                "Returns the full chat context for an analysis record: default playbook, available playbooks, " +
                "inline action chips derived from sprk_playbookcapabilities, knowledge sources, commands, " +
                "and analysis metadata. The caller must be allowed to read the analysis (the same rule as " +
                "GET /api/ai/analysis/{analysisId}); a refused, unknown or unresolvable analysis returns 404. " +
                "Results are Redis-cached for 30 minutes per tenant, analysis and host entity type. " +
                "Optional query parameters: entityType, entityId for the host-entity command catalog (ADR-013).")
            .Produces<AnalysisChatContextResponse>(200)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(404)
            .ProducesProblem(429);

        return app;
    }

    // =========================================================================
    // Handler
    // =========================================================================

    /// <summary>
    /// Resolve the analysis chat context for the given <paramref name="analysisId"/>.
    ///
    /// GET /api/ai/chat/context-mappings/analysis/{analysisId:guid}
    ///
    /// Runs only after <see cref="AnalysisAuthorizationFilterExtensions.AddAnalysisRecordAuthorizationFilter{TBuilder}"/>
    /// allowed the caller to read the <c>sprk_analysis</c> record (the analysis-read rule, then the external document
    /// withholding); every refusal is answered by the filter with the uniform 404.
    ///
    /// Extracts tenantId from the caller's JWT claims (ADR-014 — tenant-scoped cache keys).
    /// Optionally accepts <c>entityType</c> and <c>entityId</c> query parameters: they flow into the
    /// <see cref="ChatHostContext"/> for the host-entity command catalog (ADR-013). No record they name is read.
    ///
    /// Resolution is delegated to <see cref="AnalysisChatContextResolver"/> which applies
    /// Redis caching (ADR-009) and Dataverse fallback resolution. When the resolver returns null
    /// (record not found or resolution failure) the route answers the SAME uniform 404 as a refusal, so an
    /// unknown id and a refused id cannot be told apart.
    /// </summary>
    private static async Task<IResult> GetAnalysisChatContextAsync(
        Guid analysisId,
        HttpContext httpContext,
        AnalysisChatContextResolver resolver,
        ILogger<AnalysisChatContextResolver> logger,
        string? entityType = null,
        string? entityId = null,
        CancellationToken cancellationToken = default)
    {
        // Extract tenantId from JWT claims (ADR-014). A token without one answers the same uniform 404 as a refusal,
        // so the status does not differ between an analysis the caller may read and one it may not (GitHub #4309).
        var tenantId = ExtractTenantId(httpContext);
        if (string.IsNullOrEmpty(tenantId))
        {
            logger.LogWarning(
                "Tenant ID not found in claims for analysis context request {AnalysisId}; uniform 404",
                analysisId);

            return FinanceAuthorizationFilter.UniformRecordNotFound(httpContext);
        }

        logger.LogDebug(
            "Resolving analysis chat context for {AnalysisId} (tenant={TenantId})",
            analysisId, tenantId);

        // Build optional ChatHostContext from query parameters (ADR-013). Only a known parent entity type selects a
        // host-entity command catalog (GitHub #4309): anything else is treated as no host context. A valid type is
        // canonicalised to lower case (the normaliser keeps the caller's casing for types it does not map), so the cache
        // key and the command catalog never carry caller-chosen text or casing.
        ChatHostContext? hostContext = null;
        if (!string.IsNullOrWhiteSpace(entityType) && !string.IsNullOrWhiteSpace(entityId))
        {
            var candidate = new ChatHostContext(entityType.Trim(), entityId.Trim());
            if (candidate.IsValid())
            {
                hostContext = candidate with { EntityType = candidate.EntityType.ToLowerInvariant() };
            }
        }

        var result = await resolver.ResolveAsync(analysisId.ToString(), tenantId, hostContext, cancellationToken);

        if (result is null)
        {
            logger.LogWarning(
                "Analysis chat context not found for {AnalysisId} (tenant={TenantId})",
                analysisId, tenantId);

            return FinanceAuthorizationFilter.UniformRecordNotFound(httpContext);
        }

        // The resolver reads the analysis's playbook app-only and caches one response for every reader of the analysis.
        // Its identity (id, name, description) goes only to a caller who may use that playbook, by the same decision as
        // GET /api/ai/playbooks/{id} and the chat session's playbook (GitHub #4309); otherwise the response carries the
        // default name, no playbook and the default inline actions: the same shape as an analysis with no playbook, so the
        // response does not reveal that an unusable playbook exists or what it can do.
        if (Guid.TryParse(result.DefaultPlaybookId, out var playbookId) && playbookId != Guid.Empty
            && !await PlaybookAuthorizationFilter.IsPlaybookUseAllowedForCallerAsync(httpContext, playbookId, "analysisContext.playbook"))
        {
            logger.LogInformation(
                "Analysis chat context for {AnalysisId}: playbook {PlaybookId} not usable by the caller; playbook identity withheld",
                analysisId, playbookId);
            result = result with
            {
                DefaultPlaybookId = string.Empty,
                DefaultPlaybookName = AnalysisChatContextResolver.DefaultPlaybookName,
                AvailablePlaybooks = [],
                InlineActions = AnalysisChatContextResolver.DefaultInlineActions.ToList(),
            };
        }

        logger.LogDebug(
            "Analysis chat context resolved for {AnalysisId}: PlaybookId={PlaybookId}, Actions={ActionCount}, Commands={CommandCount}",
            analysisId,
            result.DefaultPlaybookId,
            result.InlineActions.Count,
            result.Commands?.Count ?? 0);

        return TypedResults.Ok(result);
    }

    // =========================================================================
    // Private helpers
    // =========================================================================

    /// <summary>
    /// Extracts the tenant ID from Azure AD JWT claims (<c>tid</c>, dual-form).
    /// Tenant comes from the caller's authenticated principal and from nothing else (task 059 — see Infrastructure/Authentication/TenantResolution).
    /// </summary>
    private static string? ExtractTenantId(HttpContext httpContext)
    {
        // Primary: 'tid' claim from Azure AD JWT token
        // Microsoft.Identity.Web may map 'tid' to the long-form URI claim
        var tenantId = TenantResolution.ResolveTenantId(httpContext.User);

        return tenantId;
    }
}
