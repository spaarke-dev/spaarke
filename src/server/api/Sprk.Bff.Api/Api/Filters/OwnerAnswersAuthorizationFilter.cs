using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Ai.Membership;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>Extension methods for adding <see cref="OwnerAnswersAuthorizationFilter"/> to endpoints.</summary>
public static class OwnerAnswersAuthorizationFilterExtensions
{
    /// <summary>
    /// Admits only an application (app-only) token carrying <see cref="OwnerAnswersAuthorizationFilter.AppRoleValue"/> whose identity
    /// is one enabled application user of this environment. ADR-008: authorization in an endpoint filter, not middleware.
    /// </summary>
    public static TBuilder AddOwnerAnswersAuthorizationFilter<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new OwnerAnswersAuthorizationFilter.AnswerRoute());
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            return await new OwnerAnswersAuthorizationFilter(
                    services.GetRequiredService<IGenericEntityService>(),
                    services.GetRequiredService<IConfiguration>(),
                    services.GetRequiredService<ILogger<OwnerAnswersAuthorizationFilter>>())
                .InvokeAsync(context, next).ConfigureAwait(false);
        });
    }
}

/// <summary>
/// Who may ask the owner-answers route (data-onboarding task 015 slice 4e-2): the migration identity, and nothing else.
/// </summary>
/// <remarks>
/// <para><b>The token.</b> App-only, of this tenant, for this API, carrying <see cref="AppRoleValue"/> (<see cref="AppOnlyRoleToken"/>).
/// The role opens no other route, and it is assigned to the migration identity only. Its token still authenticates on routes that ask
/// only for a signed-in caller.</para>
/// <para><b>The identity.</b> The token's object id names exactly one <c>systemuser</c>, enabled and an application user. None, two,
/// a disabled one or a person is 403. A read that failed is 503. The batch route then compares this <c>systemuserid</c> with the one
/// that claimed the batch.</para>
/// <para><b>Order.</b> All of it is decided before anything about the batch is read.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="KeylessProofAuthorizationFilter"/>. Extension: it admits
/// by role alone and its role is held by another identity; the token test is shared, the identity is this filter's. Cost of doing
/// nothing: the route could not tell which identity asks.</para>
/// </remarks>
public sealed class OwnerAnswersAuthorizationFilter : IEndpointFilter
{
    /// <summary>The app role, <c>allowedMemberTypes: ["Application"]</c>.</summary>
    public const string AppRoleValue = "Onboarding.OwnerAnswers";

    internal const string UnauthenticatedCode = "sdap.access.deny.unauthenticated";
    internal const string RoleCode = "sdap.access.deny.owner_answers_role";
    internal const string IdentityCode = "sdap.access.deny.owner_answers_identity";
    internal const string UnavailableCode = "ONBOARDING_OWNER_ANSWERS_UNAVAILABLE";

    private const string DisabledColumn = "isdisabled";
    private static readonly object CallerKey = new();

    private readonly IGenericEntityService _dataverse;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OwnerAnswersAuthorizationFilter> _logger;

    public OwnerAnswersAuthorizationFilter(
        IGenericEntityService dataverse, IConfiguration configuration, ILogger<OwnerAnswersAuthorizationFilter> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Marks a route this filter is attached to.</summary>
    internal sealed class AnswerRoute;

    /// <summary>
    /// The application id of the token when the request calls an answer route with a token this filter's role test admits; else null.
    /// For the "job-submission" rate policy, which runs before the filter. It admits nobody.
    /// </summary>
    internal static string? ImportApplicationOf(HttpContext http)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<AnswerRoute>() is null || http.User.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
        var applicationId = http.User.FindFirst("appid")?.Value ?? http.User.FindFirst("azp")?.Value;
        return !string.IsNullOrWhiteSpace(applicationId)
               && AppOnlyRoleToken.IsAdmitted(http.User, configuration["AzureAd:TenantId"], configuration["AzureAd:ClientId"], AppRoleValue)
            ? applicationId.Trim().ToLowerInvariant()
            : null;
    }

    /// <summary>The caller's <c>systemuserid</c>, set only when the filter admitted the request.</summary>
    internal static Guid? CallerOf(HttpContext http) => http.Items.TryGetValue(CallerKey, out var caller) ? caller as Guid? : null;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: "An application token for this API is required.",
                extensions: new Dictionary<string, object?>
                {
                    ["reasonCode"] = UnauthenticatedCode,
                    ["traceId"] = http.TraceIdentifier,
                });
        }

        var objectId = CallerResolution.ResolveObjectIdGuid(http.User);
        if (!AppOnlyRoleToken.IsAdmitted(http.User, _configuration["AzureAd:TenantId"], _configuration["AzureAd:ClientId"], AppRoleValue))
        {
            _logger.LogWarning("Owner answers denied ({Reason}): caller oid={ObjectId}", RoleCode, objectId);
            return ProblemDetailsHelper.Forbidden(
                RoleCode, detail: $"Only an application holding the '{AppRoleValue}' role may call this endpoint.", traceId: http.TraceIdentifier);
        }

        Guid? caller;
        try
        {
            caller = objectId is { } oid && oid != Guid.Empty
                ? await ApplicationUserOfAsync(oid, http.RequestAborted).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            _logger.LogError("Owner answers unavailable: the user of oid={ObjectId} could not be read ({Fault})", objectId, ex.GetType().Name);
            return Unavailable(http);
        }

        if (caller is not { } systemUserId)
        {
            _logger.LogWarning("Owner answers denied ({Reason}): caller oid={ObjectId}", IdentityCode, objectId);
            return ProblemDetailsHelper.Forbidden(
                IdentityCode, detail: "The calling application is not one enabled application user of this environment.", traceId: http.TraceIdentifier);
        }

        http.Items[CallerKey] = systemUserId;
        return await next(context).ConfigureAwait(false);
    }

    /// <summary>The route's one 503, retryable: something it must read could not be read.</summary>
    internal static IResult Unavailable(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "30";
        return Results.Problem(
            title: "Service Unavailable",
            detail: "The owners cannot be answered right now. Try again.",
            statusCode: StatusCodes.Status503ServiceUnavailable,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = UnavailableCode,
                ["correlationId"] = http.TraceIdentifier,
            });
    }

    /// <summary>The one enabled application user with <paramref name="objectId"/>, else null. Every user with the object id counts, a
    /// disabled one too, so two are never read as one.</summary>
    private async Task<Guid?> ApplicationUserOfAsync(Guid objectId, CancellationToken ct)
    {
        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet(DisabledColumn, ApplicationUserCheck.ApplicationIdAttribute),
            TopCount = 2,
        };
        // includes disabled: a disabled user with the same object id makes the identity ambiguous, and a disabled one alone is refused below.
        query.Criteria.AddCondition("azureactivedirectoryobjectid", ConditionOperator.Equal, objectId);
        var users = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return users is [var user]
               && user.GetAttributeValue<bool?>(DisabledColumn) == false
               && ApplicationUserCheck.IsApplicationUser(user)
               && user.Id != Guid.Empty
            ? user.Id
            : null;
    }
}
