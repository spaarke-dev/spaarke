using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Services.Onboarding;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>Adds <see cref="ImportBatchAuthorizationFilter"/> to an onboarding route.</summary>
public static class ImportBatchAuthorizationFilterExtensions
{
    /// <summary>Admits only callers who hold <paramref name="capability"/> (ADR-008: the route's authorization lives in its filter).</summary>
    public static TBuilder AddImportBatchAuthorizationFilter<TBuilder>(this TBuilder builder, OnboardingCapability capability)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var authority = context.HttpContext.RequestServices.GetRequiredService<OnboardingCapabilityAuthority>();
            return await new ImportBatchAuthorizationFilter(authority, capability).InvokeAsync(context, next).ConfigureAwait(false);
        });

    /// <summary>
    /// Admits only callers who hold <paramref name="capability"/> on the batch named by the route value <paramref name="batchRouteValue"/>
    /// (task 048, <see cref="OnboardingCapabilityAuthority.DecideForBatchAsync"/>): a non-member and an unknown or foreign batch get ONE
    /// 404 (<see cref="ImportBatchAuthorizationFilter.BatchNotFound"/>); every other refusal is the usual 403.
    /// </summary>
    public static TBuilder AddImportBatchAuthorizationFilter<TBuilder>(this TBuilder builder, OnboardingCapability capability, string batchRouteValue)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchRouteValue);
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var authority = context.HttpContext.RequestServices.GetRequiredService<OnboardingCapabilityAuthority>();
            return await new ImportBatchAuthorizationFilter(authority, capability, batchRouteValue).InvokeAsync(context, next).ConfigureAwait(false);
        });
    }
}

/// <summary>
/// The onboarding admin routes' authorization (spaarke-data-onboarding-r1 task 036c; ADR-008, ADR-028): the caller must hold the route's
/// <see cref="OnboardingCapability"/> (<see cref="OnboardingCapabilityAuthority"/>: caller from their own token, team membership read
/// app-only). Fails closed with ONE answer, 403 <see cref="CapabilityRequiredCode"/>, whatever the reason (not a member, unresolved
/// caller, missing or ambiguous team, fault, timeout); the reason is logged for operators only. It runs before the route reads anything, so
/// a non-member learns nothing about a batch, not even whether it exists. A granted decision is kept for the route
/// (<see cref="DecisionOf"/>): the person the route records is the caller this filter resolved, never a value from the request.
/// </summary>
public sealed class ImportBatchAuthorizationFilter : IEndpointFilter
{
    /// <summary>The stable code of every refusal (ADR-019).</summary>
    public const string CapabilityRequiredCode = "ONBOARDING_CAPABILITY_REQUIRED";

    private const string DecisionItemKey = "sprk.onboarding.capabilityDecision";

    /// <summary>The one 404 of a batch route: an unknown batch and one the caller may not operate are told apart by nobody (task 048).</summary>
    public const string BatchNotFoundDetail = "No import batch with that id exists.";

    private readonly OnboardingCapabilityAuthority _authority;
    private readonly OnboardingCapability _capability;
    private readonly string? _batchRouteValue;

    public ImportBatchAuthorizationFilter(OnboardingCapabilityAuthority authority, OnboardingCapability capability, string? batchRouteValue = null)
    {
        _authority = authority ?? throw new ArgumentNullException(nameof(authority));
        _capability = capability;
        _batchRouteValue = batchRouteValue;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var token = TokenHelper.ExtractBearerTokenOrNull(http);
        OnboardingCapabilityDecision decision;
        if (_batchRouteValue is null)
        {
            decision = await _authority.DecideAsync(token, _capability, http.RequestAborted).ConfigureAwait(false);
        }
        else
        {
            // The route's own :guid constraint admits only a Guid; anything else here is a batch nobody can operate.
            if (!Guid.TryParse(http.GetRouteValue(_batchRouteValue)?.ToString(), out var batchId) || batchId == Guid.Empty)
            {
                return BatchNotFound(http);
            }

            decision = await _authority.DecideForBatchAsync(token, _capability, batchId, http.RequestAborted).ConfigureAwait(false);
            if (decision.Reason is OnboardingCapabilityReason.NotAMember or OnboardingCapabilityReason.BatchUnknownOrNotOwned)
            {
                return BatchNotFound(http);
            }
        }

        if (!decision.IsGranted)
        {
            return Refusal(http);
        }

        http.Items[DecisionItemKey] = decision;
        return await next(context).ConfigureAwait(false);
    }

    /// <summary>The granted decision this filter kept for the route; null when the filter did not run or refused.</summary>
    internal static OnboardingCapabilityDecision? DecisionOf(HttpContext http) =>
        http.Items.TryGetValue(DecisionItemKey, out var value) ? value as OnboardingCapabilityDecision : null;

    /// <summary>
    /// The one 404 of a batch route (task 048): the same title, detail and code whether the batch does not exist or the caller may not
    /// operate it; the route uses it too when the batch vanishes after the filter ran.
    /// </summary>
    internal static IResult BatchNotFound(HttpContext http) =>
        Results.Problem(
            title: "Not Found",
            detail: BatchNotFoundDetail,
            statusCode: StatusCodes.Status404NotFound,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = Spaarke.Dataverse.Onboarding.ImportBatchStore.NotFoundCode,
                ["correlationId"] = http.TraceIdentifier,
            });

    /// <summary>The one refusal: 403 ProblemDetails with <c>errorCode</c> and <c>correlationId</c>.</summary>
    internal static IResult Refusal(HttpContext http) =>
        Results.Problem(
            title: "Forbidden",
            detail: "You are not allowed to do this onboarding action.",
            statusCode: StatusCodes.Status403Forbidden,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = CapabilityRequiredCode,
                ["correlationId"] = http.TraceIdentifier,
            });
}
