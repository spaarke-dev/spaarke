using Sprk.Bff.Api.Api.Monitoring;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Services.Monitoring;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>Adds <see cref="DontMonitorAuthorizationFilter"/> to the Don't Monitor route.</summary>
public static class DontMonitorAuthorizationFilterExtensions
{
    /// <summary>Admits only a member of Monitoring administrators who may write the record the route names (ADR-008).</summary>
    public static TBuilder AddDontMonitorAuthorizationFilter<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var access = context.HttpContext.RequestServices.GetRequiredService<DontMonitorAccess>();
            return await new DontMonitorAuthorizationFilter(access).InvokeAsync(context, next).ConfigureAwait(false);
        });
}

/// <summary>
/// The authorization of the Don't Monitor route (spaarke-data-onboarding-r1 task 046; ADR-008, ADR-028): <see cref="DontMonitorAccess"/> on the
/// record of the route, on every call. A record the caller cannot read, one that does not exist and a table without the flag have one 404. It runs
/// before the body is read. The person it resolved is kept for the route (<see cref="PersonOf"/>), which records them and nobody else.
/// </summary>
public sealed class DontMonitorAuthorizationFilter : IEndpointFilter
{
    private const string PersonItemKey = "sprk.monitoring.dontMonitorPerson";

    private readonly DontMonitorAccess _access;

    public DontMonitorAuthorizationFilter(DontMonitorAccess access) => _access = access ?? throw new ArgumentNullException(nameof(access));

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var table = http.GetRouteValue("table") as string ?? string.Empty;
        _ = Guid.TryParse(http.GetRouteValue("id")?.ToString(), out var id);
        var decision = await _access.DecideAsync(TokenHelper.ExtractBearerTokenOrNull(http), table, id, http.RequestAborted).ConfigureAwait(false);
        if (decision.Status != DontMonitorStatus.Ok)
            return DontMonitorEndpoints.Refusal(http, new DontMonitorResult(decision.Status));

        http.Items[PersonItemKey] = decision.SystemUserId;
        return await next(context).ConfigureAwait(false);
    }

    /// <summary>The person this filter admitted; null when it did not run or refused.</summary>
    internal static Guid? PersonOf(HttpContext http) =>
        http.Items.TryGetValue(PersonItemKey, out var value) ? value as Guid? : null;
}
