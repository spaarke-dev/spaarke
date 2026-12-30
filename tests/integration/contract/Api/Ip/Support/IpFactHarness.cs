using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061 (fix round 1): the construction the IP fact source's tests share: the source over a scenario and an access
/// probe double, the caller, and the request context the route's access filter leaves behind (its published answer for the right).
/// </summary>
internal static class IpFactHarness
{
    internal static (IpFactSource Source, CallerRecordAccessProbeDouble Probe) SourceFor(
        IpFactsScenario scenario, Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe, ILogger<IpFactSource>? log = null,
        IReadOnlySet<Guid>? bffApplicationIds = null)
    {
        var access = probe(scenario);
        var runs = new IpWizardRunWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System,
            NullLogger<IpWizardRunWriter>.Instance);
        return (new IpFactSource(scenario.World.Entities.Object, access, runs, IpReinstatementSamples.Reader(scenario.World.Entities.Object, bffApplicationIds: bffApplicationIds), log ?? NullLogger<IpFactSource>.Instance), access);
    }

    internal static ClaimsPrincipal UserPrincipal(Guid? oid = null) =>
        new(new ClaimsIdentity([new Claim("oid", (oid ?? IpFactsScenario.CallerOid).ToString("D"))], "test"));

    internal static FactCaller UserCaller(Guid? oid = null) => FactCaller.ForUser(UserPrincipal(oid));

    /// <summary>A request as the route's access filter leaves it after it allowed <paramref name="rights"/> on the right: its published answer is in <c>Items</c>.</summary>
    internal static HttpContext RouteContext(Guid rightId, AccessRights rights = AccessRights.Read, ClaimsPrincipal? user = null, string entitySet = IpFactSource.RightEntitySet)
    {
        var context = BareContext(user);
        context.Items[RecordRouteAccessAuthorizationFilter.AuthorizedRightsItemKey] =
            new RecordRouteAccessAuthorizationFilter.AuthorizedRouteRecord(entitySet, rightId, rights);
        return context;
    }

    /// <summary>A request the access filter has NOT decided anything on.</summary>
    internal static HttpContext BareContext(ClaimsPrincipal? user = null) => new DefaultHttpContext { User = user ?? UserPrincipal() };
}
