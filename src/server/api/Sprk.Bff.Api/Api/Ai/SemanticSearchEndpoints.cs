using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// Semantic search endpoints for hybrid search (vector + keyword).
/// Follows ADR-001 (Minimal API) and ADR-008 (endpoint filters).
/// </summary>
/// <remarks>
/// <para>
/// Provides endpoints for:
/// - Hybrid semantic search (RRF, vector-only, keyword-only modes)
/// - Document count for pagination
/// </para>
/// <para>
/// Multi-tenant support via tenantId extracted from user's Azure AD token.
/// Scope-based authorization via SemanticSearchAuthorizationFilter.
/// </para>
/// </remarks>
public static class SemanticSearchEndpoints
{
    /// <summary>
    /// Maps semantic search endpoints to the application.
    /// </summary>
    public static IEndpointRouteBuilder MapSemanticSearchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai/search")
            .RequireAuthorization()
            .WithTags("AI Semantic Search");

        // POST /api/ai/search - Execute semantic search
        group.MapPost("/", Search)
            .AddSemanticSearchAuthorizationFilter()
            .RequireRateLimiting("ai-batch")
            .WithName("SemanticSearch")
            .WithSummary("Execute hybrid semantic search")
            .WithDescription("Executes hybrid search combining vector and keyword search with optional semantic ranking. Supports RRF (default), vector-only, and keyword-only modes.")
            .Produces<SemanticSearchResponse>()
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(500)
            .ProducesProblem(503); // ACCESS_CHECK_UNAVAILABLE: a request-phase access check could not run (#3699)

        // POST /api/ai/search/count - Get count of matching documents
        group.MapPost("/count", Count)
            .AddSemanticSearchAuthorizationFilter()
            .RequireRateLimiting("ai-batch")
            .WithName("SemanticSearchCount")
            .WithSummary("Get count of matching documents")
            .WithDescription("Returns the count of documents matching the search criteria without retrieving full results. Useful for pagination UI.")
            .Produces<SemanticSearchCountResponse>()
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(500)
            .ProducesProblem(503); // ACCESS_CHECK_UNAVAILABLE: a request-phase access check could not run (#3699)

        return app;
    }

    /// <summary>
    /// Execute hybrid semantic search.
    /// </summary>
    private static async Task<IResult> Search(
        [FromBody] SemanticSearchRequest request,
        ISemanticSearchService searchService,
        AuthorizationService authorizationService,
        Sprk.Bff.Api.Services.Ai.PublicContracts.IRetrievalAccessTrim accessTrim,
        IDataProtectionProvider dataProtection,
        HttpContext httpContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("SemanticSearchEndpoints");

        // Extract tenant ID from Azure AD token
        var tenantId = ExtractTenantId(httpContext);
        if (string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(
                statusCode: 401,
                title: "Unauthorized",
                detail: "Tenant identity not found in authentication token");
        }

        // Validate scope
        var scopeValidation = ValidateScope(request);
        if (scopeValidation != null)
        {
            return scopeValidation;
        }

        // Validate filters
        var filtersValidation = ValidateFilters(request);
        if (filtersValidation != null)
        {
            return filtersValidation;
        }

        // Validate page options (GitHub #3440)
        var optionsValidation = ValidateOptions(request);
        if (optionsValidation != null)
        {
            return optionsValidation;
        }

        // The filter's decision. Absent = the filter did not run: refuse rather than serve unfiltered.
        if (httpContext.Items[SemanticSearchAuthorization.HttpContextItemsKey]
            is not SemanticSearchAuthorization authorization)
        {
            logger.LogError(
                "Semantic search reached the handler with no authorization decision — "
                + "AddSemanticSearchAuthorizationFilter is not applied to this route. Refusing.");

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Authorization context not available.");
        }

        // GitHub #3422: a cross-record page is continued only by the cursor the previous page returned; the caller does
        // not choose where in the index it starts. Other scopes page by offset and take no cursor.
        var now = (httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        IDataProtector? cursorProtector = null;
        var pageRequest = request;
        if (authorization.RequiresPerRowParentAuthorization)
        {
            cursorProtector = dataProtection.CreateProtector(SemanticSearchCursor.Purpose);
            if (SemanticSearchCursor.StartOf(cursorProtector, request, tenantId, ExtractCallerObjectId(httpContext), now) is not { } start)
            {
                return request.Options?.Cursor is null ? CrossRecordOffsetRefused() : InvalidCursor();
            }

            pageRequest = request with
            {
                Options = (request.Options ?? new SearchOptions()) with { Offset = start, Cursor = null },
            };
        }
        else if (request.Options?.Cursor is not null)
        {
            return InvalidCursor();
        }

        try
        {
            logger.LogDebug(
                "Executing semantic search for tenant {TenantId}, scope={Scope}, mode={Mode}",
                tenantId, request.Scope, request.Options?.HybridMode ?? "rrf");

            // The result-level enforcement of the filter's decision (narrowing, the scope=all candidate pool and
            // per-row parent check, pointer stripping, counts, PARTIAL_RESULTS, the readable-document trim) has ONE
            // owner, shared with the MCP document search tool (spaarkeai-mcp-bff-api-r2 task 027). This handler binds
            // and maps.
            var access = await SemanticSearchAuthorizationFilter.SearchAndAuthorizeResultsAsync(
                httpContext,
                // GitHub #3422: for scope=all, the request with the cursor's index start as its offset.
                pageRequest,
                authorization,
                tenantId,
                searchService.SearchAsync,
                authorizationService,
                accessTrim,
                logger,
                cancellationToken);

            if (access is not { Outcome: SemanticSearchAccessOutcome.Allowed, Response: { } response })
            {
                // CallerContextUnavailable: a scope=all search found no caller identity or bearer token after the
                // filter had seen both. Never the unfiltered cross-record answer.
                return Results.Problem(
                    statusCode: 500,
                    title: "Internal Server Error",
                    detail: "Caller context not available.");
            }

            if (cursorProtector is not null)
            {
                // GitHub #3422: where the next cross-record page starts is returned only as an opaque cursor.
                var callerObjectId = ExtractCallerObjectId(httpContext);
                response = response with
                {
                    Metadata = response.Metadata with
                    {
                        NextCursor = response.Metadata.NextOffset is { } next && !string.IsNullOrEmpty(callerObjectId)
                            ? SemanticSearchCursor.Issue(cursorProtector, request, tenantId, callerObjectId, next, now)
                            : null,
                        NextOffset = null,
                    }
                };
            }

            logger.LogInformation(
                "Semantic search completed for tenant {TenantId}: {ReturnedResults}/{TotalResults} results in {DurationMs}ms",
                tenantId, response.Metadata?.ReturnedResults, response.Metadata?.TotalResults, response.Metadata?.SearchDurationMs);

            return Results.Ok(response);
        }
        catch (Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException)
        {
            // multi-container-multi-index-r1 FR-BFF-07 (task 016) — rethrow so the
            // global `UseExceptionHandler` middleware (MiddlewarePipelineExtensions)
            // renders the canonical ProblemDetails JSON per ADR-019. Without this,
            // the generic `catch (Exception)` below would convert
            // `INDEX_NOT_ALLOWED` (statusCode 400) into a 500 response — breaking
            // NFR-08 (rejected index name MUST surface as ProblemDetails 400).
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller went away (the Console aborts a superseded search): not a server error (GitHub #3488).
            logger.LogInformation("Semantic search for tenant {TenantId} was cancelled by the caller", tenantId);
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Semantic search failed for tenant {TenantId}", tenantId);
            return Results.Problem(
                title: "Search Failed",
                // Fixed text, never ex.Message (issue #3212): exception text can carry endpoints, index names and
                // query fragments. The exception is logged above.
                detail: "The search could not be completed. Try again, and contact support if it persists.",
                statusCode: 500,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = SearchErrorCodes.SemanticSearchFailed
                });
        }
    }

    /// <summary>
    /// Get count of documents matching search criteria.
    /// </summary>
    private static async Task<IResult> Count(
        [FromBody] SemanticSearchRequest request,
        ISemanticSearchService searchService,
        HttpContext httpContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("SemanticSearchEndpoints");

        // Extract tenant ID from Azure AD token
        var tenantId = ExtractTenantId(httpContext);
        if (string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(
                statusCode: 401,
                title: "Unauthorized",
                detail: "Tenant identity not found in authentication token");
        }

        // Validate scope
        var scopeValidation = ValidateScope(request);
        if (scopeValidation != null)
        {
            return scopeValidation;
        }

        // Validate filters
        var filtersValidation = ValidateFilters(request);
        if (filtersValidation != null)
        {
            return filtersValidation;
        }

        if (httpContext.Items[SemanticSearchAuthorization.HttpContextItemsKey]
            is not SemanticSearchAuthorization authorization)
        {
            logger.LogError(
                "Semantic search count reached the handler with no authorization decision — "
                + "AddSemanticSearchAuthorizationFilter is not applied to this route. Refusing.");

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Authorization context not available.");
        }

        // The count's half of the decision (scope=all refused, every other scope narrowed to what was authorized) is
        // owned by the filter, next to the decision itself (spaarkeai-mcp-bff-api-r2 task 027). This handler maps.
        var countAccess = SemanticSearchAuthorizationFilter.DecideCount(request, authorization, logger);
        if (countAccess is not { Outcome: SemanticSearchAccessOutcome.Allowed, CountRequest: { } countRequest })
        {
            return Results.Problem(
                statusCode: 403,
                title: "Forbidden",
                detail: countAccess.Detail,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = countAccess.ReasonCode,
                    ["code"] = countAccess.ReasonCode,
                    ["correlationId"] = httpContext.TraceIdentifier
                });
        }

        try
        {
            logger.LogDebug(
                "Executing semantic search count for tenant {TenantId}, scope={Scope}",
                tenantId, request.Scope);

            var response = await searchService.CountAsync(countRequest, tenantId, cancellationToken);

            // GitHub #3699: a count over only the ids confirmed readable says so, as a partial search page does.
            if (countAccess.AccessCheckIncomplete)
            {
                response = SemanticSearchAuthorizationFilter.WithPartialAccessCheckWarnings(response);
            }

            logger.LogInformation(
                "Semantic search count completed for tenant {TenantId}: {Count} documents",
                tenantId, response.Count);

            return Results.Ok(response);
        }
        catch (Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException)
        {
            // multi-container-multi-index-r1 FR-BFF-07 (task 016) — rethrow so the
            // global `UseExceptionHandler` middleware renders the canonical
            // ProblemDetails JSON per ADR-019 (e.g., 400 INDEX_NOT_ALLOWED).
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller went away: not a server error (GitHub #3488).
            logger.LogInformation("Semantic search count for tenant {TenantId} was cancelled by the caller", tenantId);
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Semantic search count failed for tenant {TenantId}", tenantId);
            return Results.Problem(
                title: "Count Failed",
                // Fixed text, never ex.Message (issue #3212); see Search.
                detail: "The count could not be completed. Try again, and contact support if it persists.",
                statusCode: 500,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = SearchErrorCodes.SemanticSearchCountFailed
                });
        }
    }

    /// <summary>
    /// Extract the caller's Entra object id. Mirrors the filter's extraction so both halves of the decision
    /// identify the caller identically — and that mirror is load-bearing, because this value reaches the
    /// per-row authorization check (SemanticSearchAuthorizationFilter.AuthorizeRowsByParentAsync) and the #3422 cursor binding,
    /// not just a log line.
    /// </summary>
    /// <remarks>
    /// Was <c>FindFirst("oid") ?? FindFirst(ClaimTypes.NameIdentifier)</c> until 2026-08-27. Under this
    /// app's inbound claim mapping (ON, the default) .NET renames <c>oid</c> to the
    /// <c>.../objectidentifier</c> schema URI, so <c>FindFirst("oid")</c> is ALWAYS null and the tail ran
    /// every time — resolving <c>sub</c>, which is pairwise per user+app and joins no Dataverse
    /// <c>systemuser</c>. Fixed via <see cref="CallerResolution.ResolveObjectId"/>, which pairs both names
    /// correctly.
    ///
    /// <para>Caught by <c>CallerIdentityGuardTests.Rule1</c> (PR #840) AFTER the sibling filter had already
    /// been fixed — the filter fix alone silently BROKE the mirror this comment asserts, leaving the gate
    /// resolving <c>oid</c> and the handler resolving <c>sub</c>. A mechanical ratchet caught what review
    /// did not.</para>
    /// </remarks>
    private static string? ExtractCallerObjectId(HttpContext httpContext) =>
        CallerResolution.ResolveObjectId(httpContext.User);

    /// <summary>
    /// Extract tenant ID from Azure AD token claims.
    /// </summary>
    private static string? ExtractTenantId(HttpContext httpContext)
    {
        const string TidClaim = "tid";
        const string AltTidClaim = "http://schemas.microsoft.com/identity/claims/tenantid";

        return httpContext.User.FindFirst(TidClaim)?.Value
            ?? httpContext.User.FindFirst(AltTidClaim)?.Value;
    }

    /// <summary>GitHub #3422: the cursor cannot continue this search (malformed, expired, or for another caller or search).</summary>
    private static IResult InvalidCursor() =>
        Results.Problem(new ProblemDetails
        {
            Title = "Invalid Cursor",
            Detail = "This search cannot be continued from that point. Run the search again from the first page.",
            Status = 400,
            Extensions = { ["code"] = SearchErrorCodes.InvalidCursor }
        });

    /// <summary>GitHub #3422: a cross-record search does not take an offset; it is continued by cursor.</summary>
    private static IResult CrossRecordOffsetRefused() =>
        Results.Problem(new ProblemDetails
        {
            Title = "Invalid Offset",
            Detail = "A cross-record search (scope=all) is continued with options.cursor set to the previous response's "
                     + "metadata.nextCursor; options.offset must be 0.",
            Status = 400,
            Extensions = { ["code"] = SearchErrorCodes.InvalidOffset, ["option"] = "offset" }
        });

    /// <summary>
    /// Validate request scope.
    /// </summary>
    private static IResult? ValidateScope(SemanticSearchRequest request)
    {
        // Validate scope value
        if (!SearchScope.IsValid(request.Scope))
        {
            return Results.Problem(new ProblemDetails
            {
                Title = "Invalid Scope",
                Detail = $"Invalid scope value '{request.Scope}'. Valid values: all, entity, documentIds.",
                Status = 400,
                Extensions = { ["code"] = SearchErrorCodes.InvalidScope }
            });
        }

        // Validate entity scope has required fields
        if (string.Equals(request.Scope, SearchScope.Entity, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(request.EntityType))
            {
                return Results.Problem(new ProblemDetails
                {
                    Title = "Entity Type Required",
                    Detail = "entityType is required when scope=entity.",
                    Status = 400,
                    Extensions = { ["code"] = SearchErrorCodes.EntityTypeRequired }
                });
            }

            if (string.IsNullOrWhiteSpace(request.EntityId))
            {
                return Results.Problem(new ProblemDetails
                {
                    Title = "Entity ID Required",
                    Detail = "entityId is required when scope=entity.",
                    Status = 400,
                    Extensions = { ["code"] = SearchErrorCodes.EntityIdRequired }
                });
            }
        }

        // Validate documentIds scope has required fields
        if (string.Equals(request.Scope, SearchScope.DocumentIds, StringComparison.OrdinalIgnoreCase))
        {
            if (request.DocumentIds == null || request.DocumentIds.Count == 0)
            {
                return Results.Problem(new ProblemDetails
                {
                    Title = "Document IDs Required",
                    Detail = "documentIds is required and must not be empty when scope=documentIds.",
                    Status = 400,
                    Extensions = { ["code"] = SearchErrorCodes.DocumentIdsRequired }
                });
            }
        }

        return null; // Validation passed
    }

    /// <summary>
    /// Validate request filters: entityTypes values, the matterTypes cap and the dateRange field.
    /// </summary>
    internal static IResult? ValidateFilters(SemanticSearchRequest request)
    {
        if (request.Filters?.EntityTypes is { Count: > 0 } entityTypes)
        {
            var invalidTypes = entityTypes
                .Where(t => !ValidEntityTypes.IsValid(t))
                .ToList();

            if (invalidTypes.Count > 0)
            {
                return Results.Problem(new ProblemDetails
                {
                    Title = "Invalid Entity Types",
                    Detail = $"Invalid entityTypes value(s): {string.Join(", ", invalidTypes.Select(t => $"'{t}'"))}. Valid values: {string.Join(", ", ValidEntityTypes.All)}.",
                    Status = 400,
                    Extensions =
                    {
                        ["code"] = SearchErrorCodes.InvalidEntityTypes,
                        ["invalidValues"] = invalidTypes,
                        ["validValues"] = ValidEntityTypes.All
                    }
                });
            }
        }

        if (request.Filters?.MatterTypes is { Count: > SearchFilters.MaxMatterTypes })
        {
            return TooManyMatterTypesProblem();
        }

        // A date range filters on a known date field only (createdAt or updatedAt); no field sent means createdAt.
        if (request.Filters?.DateRange is { Field: not null } dateRange && !DateRangeField.IsValid(dateRange.Field))
        {
            return Results.Problem(new ProblemDetails
            {
                Title = "Invalid Date Range Field",
                Detail = $"filters.dateRange.field must be one of: {string.Join(", ", DateRangeField.ValidFields)}.",
                Status = 400,
                Extensions =
                {
                    ["code"] = SearchErrorCodes.InvalidDateRangeField,
                    ["validValues"] = DateRangeField.ValidFields
                }
            });
        }

        return null; // Validation passed
    }

    /// <summary>
    /// Validate the page options against their documented ranges (GitHub #3440). The <c>[Range]</c> attributes on
    /// <see cref="SearchOptions"/> describe these ranges, but a minimal-API endpoint does not run attribute validation,
    /// so the endpoint checks them here: a value outside its range is refused, never searched as sent.
    /// </summary>
    internal static IResult? ValidateOptions(SemanticSearchRequest request)
    {
        if (request.Options is not { } options)
        {
            return null;
        }

        if (options.Limit is < 1 or > SearchOptions.MaxLimit)
        {
            return OptionOutOfRange("limit", SearchErrorCodes.InvalidLimit, $"between 1 and {SearchOptions.MaxLimit}");
        }

        // A cross-record search takes no offset at all; its own refusal (CrossRecordOffsetRefused) answers that request
        // after the authorization decision, with the accurate message.
        if (options.Offset is < 0 or > SearchOptions.MaxOffset
            && !string.Equals(request.Scope, SearchScope.All, StringComparison.OrdinalIgnoreCase))
        {
            return OptionOutOfRange("offset", SearchErrorCodes.InvalidOffset, $"between 0 and {SearchOptions.MaxOffset}");
        }

        // Written so that NaN is refused too.
        if (!(options.MinScore >= 0.0 && options.MinScore <= 1.0))
        {
            return OptionOutOfRange("minScore", SearchErrorCodes.InvalidMinScore, "between 0.0 and 1.0");
        }

        return null;
    }

    private static IResult OptionOutOfRange(string option, string code, string range) =>
        Results.Problem(new ProblemDetails
        {
            Title = "Invalid Search Option",
            Detail = $"options.{option} must be {range}.",
            Status = 400,
            Extensions = { ["code"] = code, ["option"] = option }
        });

    internal static IResult TooManyMatterTypesProblem() =>
        Results.Problem(new ProblemDetails
        {
            Title = "Too Many Matter Types",
            Detail = $"matterTypes may name at most {SearchFilters.MaxMatterTypes} values.",
            Status = 400,
            Extensions = { ["code"] = SearchErrorCodes.TooManyMatterTypes }
        });
}
