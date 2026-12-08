using System.Security.Claims;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// IDENTITY PRECONDITION for the <c>/api/communications</c> routes: the caller is authenticated and carries a
/// resolvable Entra <c>oid</c>. It is NOT a record gate and decides nothing about any record — any signed-in user
/// with an oid passes. Applied per ADR-008 (endpoint filters, not global middleware).
/// </summary>
/// <remarks>
/// <para>unified-access-control-r2 task 161 (route authorization sweep, 2026-10-02): routes described as
/// "auth-scoped via the endpoint filter" relied on this filter alone while their handlers read or wrote, as the BFF's
/// own identity, a record the caller chose. The per-record decision is
/// <see cref="CommunicationRecordAuthorizationFilter"/>, attached AFTER this filter in each such route's chain. Do not
/// add a decision service here: RouteAuthorizationGuardTests Rule B would then treat every bare use of this filter as
/// a deciding gate, so identity-only routes would look record-gated to the guard.</para>
/// </remarks>
public sealed class CommunicationAuthorizationFilter : IEndpointFilter
{
    /// <summary>The 403 reasonCode for an authenticated caller with no resolvable Entra <c>oid</c>.</summary>
    public const string NotAuthorizedReasonCode = "COMMUNICATION_NOT_AUTHORIZED";

    public ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        return CheckCallerIdentity(context.HttpContext.User) is { } refusal
            ? ValueTask.FromResult<object?>(refusal.Result)
            : next(context);
    }

    /// <summary>
    /// THE identity precondition, shared by this filter and
    /// <see cref="CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync"/> (spaarkeai-mcp-bff-api-r2 task 040): the
    /// caller is authenticated (else the 401 below) and carries a resolvable Entra <c>oid</c> (else the 403
    /// <see cref="NotAuthorizedReasonCode"/>). <c>null</c> when the caller is identified. Reads only the principal; no I/O.
    /// </summary>
    internal static CallerIdentityRefusal? CheckCallerIdentity(ClaimsPrincipal user)
    {
        // Verify the user is authenticated and has a valid identity
        if (user.Identity is not { IsAuthenticated: true })
        {
            return new CallerIdentityRefusal(
                StatusCodes.Status401Unauthorized,
                DataverseUserClientErrorCodes.UserContextRequired,
                Results.Problem(
                    title: "Unauthorized",
                    detail: "Authentication required to send communications.",
                    statusCode: StatusCodes.Status401Unauthorized));
        }

        // Verify user has a valid object ID claim (Azure AD oid)
        var userId = CallerResolution.ResolveObjectId(user);

        if (string.IsNullOrEmpty(userId))
        {
            return new CallerIdentityRefusal(
                StatusCodes.Status403Forbidden,
                NotAuthorizedReasonCode,
                ProblemDetailsHelper.Forbidden(NotAuthorizedReasonCode));
        }

        return null;
    }

    /// <summary>
    /// An identity refusal: the HTTP status, a machine-readable code (the 401 body carries none, so a non-HTTP host gets
    /// <see cref="DataverseUserClientErrorCodes.UserContextRequired"/>; the 403 carries <see cref="NotAuthorizedReasonCode"/>), and
    /// the exact result this filter returns.
    /// </summary>
    internal sealed record CallerIdentityRefusal(int Status, string ReasonCode, IResult Result);
}
