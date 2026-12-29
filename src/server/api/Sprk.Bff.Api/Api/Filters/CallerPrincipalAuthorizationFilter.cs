// teams-app-r1 Task 025 (2026-08-05) — Principal-agnostic caller authorization filter (R2 FR-22).
//
// The single ADR-008 endpoint filter for the dual-scheme /api/v1/external collaboration group. It
// runs AFTER the multi-scheme policy has authenticated the token (CIAM or workforce), resolves the
// caller to a plane-agnostic CallerPrincipal via ICallerPrincipalResolver, and:
//   - on deny → returns the strategy's ProblemDetails (401 missing-claims / 403 not-resolved / etc.)
//   - on success → sets CallerPrincipal on HttpContext.Items and continues.
//
// It replaced the retired CIAM-only external-caller filter on this group, so the workforce plane is
// served by the SAME endpoints as the external SPA. The CIAM strategy inside the resolver began as a
// byte-for-byte port of that filter (R2 guardrail #3); since uac-r2 task 135 (C1) it runs the same
// contact-plane composition and veto pipeline as the workforce contact plane.
//
// ADR-008: per-endpoint (here, group-level) filter — no global middleware.
// ADR-019: ProblemDetails on every 401/403.

using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// Extension that adds principal-agnostic caller authorization to the collaboration surface.
/// </summary>
public static class CallerPrincipalAuthorizationFilterExtensions
{
    /// <summary>
    /// Adds the <see cref="CallerPrincipalAuthorizationFilter"/> to an endpoint (or route group).
    /// Resolves the CIAM-or-workforce caller to a <see cref="CallerPrincipal"/> on HttpContext.Items.
    /// #4817: composes only the root types the endpoint declares (<see cref="RootTypesReadMetadata"/>; none declared, all
    /// three), and answers 500 when the request reads one that was not composed (rule 3).
    /// </summary>
    public static TBuilder AddCallerPrincipalAuthorizationFilter<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var resolver = context.HttpContext.RequestServices
                .GetRequiredService<ICallerPrincipalResolver>();

            var rootTypes = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<RootTypesReadMetadata>()?.For(context)
                ?? RootTypesNeeded.All;
            var resolution = await resolver
                .ResolveAsync(context.HttpContext, context.HttpContext.RequestAborted, rootTypes)
                .ConfigureAwait(false);

            if (!resolution.IsResolved)
            {
                // Strategy already logged the reason; short-circuit with its ProblemDetails result.
                return resolution.Failure;
            }

            context.HttpContext.Items[CallerPrincipal.HttpContextItemsKey] = resolution.Principal;
            try
            {
                return await next(context);
            }
            catch (RootTypeNotComposedException ex)
            {
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger(typeof(CallerPrincipalAuthorizationFilterExtensions))
                    .LogError(ex, "[CALLER] {Endpoint} read a root type it does not declare; the request fails (#4817).",
                        context.HttpContext.GetEndpoint()?.DisplayName);
                return Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "Internal Server Error",
                    detail: "An unexpected error occurred.",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = RootTypeNotComposedCode });
            }
        });
    }

    /// <summary>#4817: the error code of a request that read a root type it did not compose.</summary>
    internal const string RootTypeNotComposedCode = "EXT_SCOPE_NOT_COMPOSED";
}
