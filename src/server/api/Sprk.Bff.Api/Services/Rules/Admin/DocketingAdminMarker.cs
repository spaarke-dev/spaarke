using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>
/// The docketing administrator marker (spaarke-rules-engine-r1 task 418; owner decision 2026-12-11, option A): a docketing admin route
/// is for a caller who passes the existing <c>SystemAdmin</c> policy (Admin or SystemAdmin app role, the route's own
/// <c>RequireAuthorization("SystemAdmin")</c>) AND holds the Dataverse privilege <see cref="PrivilegeName"/> (Read on
/// <c>sprk_rulesimulation</c>), which only the "Docketing administrator" security role grants (task 700 creates it). The privilege is
/// asked of Dataverse AS THE CALLER, the billing-admin marker's shape (<c>BillingAdminAuthorization</c>,
/// <see cref="CallerRecordAccessProbe.CallerPrivilegeAnswerAsync"/>): Held passes, NotHeld is 403, and a fault, an exception or no probe
/// is 403 <c>system_failure</c> (fail closed; ADR-028). A Held answer must also come from a role assigned to the caller's own systemuser
/// (<see cref="DocketingAdminRoleGrant"/>, uac-r2 K4): a privilege inherited only through a team is NotHeld.
/// </summary>
/// <remarks>
/// <para>An ADR-008 endpoint filter that narrows who may call; it decides nothing about any record. Chained AFTER
/// <c>RequireAuthorization("SystemAdmin")</c>, so an anonymous caller is still 401 and a non-admin 403 before the probe is asked.</para>
/// <para>§11: (1) Existing: the <c>SystemAdmin</c> policy, and <c>FinanceAuthorizationFilter</c>'s billing-admin marker
/// (<c>prvReadsprk_billingrulescope</c>). (2) Extension: the billing marker names a billing table and runs inside the finance filter's
/// record checks; this is the same probe call with the docketing table (owner decision 2026-12-11). (3) Cost of doing nothing: every
/// platform administrator could change the docketing settings and import rules releases (design 16.3, FR-26).</para>
/// </remarks>
public static class DocketingAdminMarker
{
    /// <summary>The privilege that marks a docketing administrator: Read on <c>sprk_rulesimulation</c> (schema name <c>sprk_RuleSimulation</c>; the probe compares ordinal-ignore-case).</summary>
    public const string PrivilegeName = "prvReadsprk_RuleSimulation";

    /// <summary>The <c>errorCode</c> of a caller who is a platform administrator but not a docketing administrator.</summary>
    public const string NotDocketingAdministrator = "rules.admin.not_docketing_admin";

    /// <summary>The <c>errorCode</c> when the privilege could not be asked (fail closed).</summary>
    public const string SystemFailure = "rules.admin.system_failure";

    /// <summary>
    /// Adds the docketing administrator check to the route(s): the caller must hold <see cref="PrivilegeName"/>, asked as the caller.
    /// Chain it after <c>RequireAuthorization("SystemAdmin")</c>.
    /// </summary>
    public static TBuilder RequireDocketingAdministrator<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var answer = await AskAsync(http).ConfigureAwait(false);
            return answer switch
            {
                CallerPrivilegeAnswer.Held => await next(context).ConfigureAwait(false),
                CallerPrivilegeAnswer.NotHeld => Forbidden(http, NotDocketingAdministrator, FinanceAuthorizationFilter.InsufficientPrivilegeReasonCode,
                    "The caller is not a docketing administrator (the Docketing administrator security role is required)."),
                _ => Forbidden(http, SystemFailure, FinanceAuthorizationFilter.SystemFailureReasonCode,
                    "The docketing administrator check could not be made."),
            };
        });

    /// <summary>The probe's answer for the caller; any fault, exception or missing probe is <see cref="CallerPrivilegeAnswer.Faulted"/>.</summary>
    internal static async Task<CallerPrivilegeAnswer> AskAsync(HttpContext http)
    {
        var services = http.RequestServices;
        var probe = services.GetService<CallerRecordAccessProbe>();
        if (probe is null)
        {
            return CallerPrivilegeAnswer.Faulted;
        }

        try
        {
            var held = await probe.CallerPrivilegeAnswerAsync(TokenHelper.ExtractBearerTokenOrNull(http), PrivilegeName, http.RequestAborted).ConfigureAwait(false);
            if (held != CallerPrivilegeAnswer.Held)
            {
                return held;
            }

            // uac-r2 K4 (413a-2b review): the probe counts team roles, and the restricted-content owner team holds the privilege. Only a
            // role assigned to the caller's own systemuser makes a docketing administrator (DocketingAdminRoleGrant); no grant service fails closed.
            return services.GetService<DocketingAdminRoleGrant>() is { } grant
                ? await grant.AskAsync(http.User, http.RequestAborted).ConfigureAwait(false)
                : CallerPrivilegeAnswer.Faulted;
        }
        catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
        {
            services.GetService<ILoggerFactory>()?.CreateLogger(typeof(DocketingAdminMarker))
                .LogError(ex, "The docketing administrator privilege could not be checked; denying (fail closed)");
            return CallerPrivilegeAnswer.Faulted;
        }
    }

    private static IResult Forbidden(HttpContext http, string errorCode, string reasonCode, string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode, ["reasonCode"] = reasonCode, ["traceId"] = http.TraceIdentifier });
}
