using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #4817: the endpoints that declare the root types they read (<see cref="RootTypesReadMetadata"/>) are exactly the reviewed
/// list, each with the types it declares, judged on the booted BFF. An undeclared endpoint composes all three, so leaving a
/// route off is always safe; adding one means reading its handler and everything it calls, then adding it here.
/// </summary>
/// <remarks>
/// Limit: the list says what was reviewed, not that it is right. A read outside a declaration fails the request at run time
/// (<see cref="RootTypeNotComposedException"/>), and <c>ExternalRootTypesReadTests</c> drives each listed route.
/// </remarks>
[Collection(BootedBffCollection.Name)]
public sealed class ExternalRootTypesDeclarationTests
{
    private const string Prefix = "/api/v1/external";

    private static readonly IReadOnlyDictionary<string, string> Reviewed = new Dictionary<string, string>
    {
        [$"GET {Prefix}/api/dataverse/metadata/{{entityLogicalName}}"] = "none",
        [$"GET {Prefix}/api/dataverse/record/{{entityLogicalName}}/{{id:guid}}"] = "module of the route's entity",
        [$"GET {Prefix}/api/dataverse/savedqueries/{{entityLogicalName}}"] = "none",
        [$"GET {Prefix}/api/dataverse/savedquery/{{savedQueryId:guid}}"] = "none",
        [$"GET {Prefix}/me/entitlements"] = "by caller",
        [$"GET {Prefix}/projects"] = "Project",
        [$"GET {Prefix}/projects/{{id:guid}}"] = "Project",
        [$"POST {Prefix}/api/dataverse/fetch"] = "module of the body's entity",
        [$"POST {Prefix}/notifications/seen"] = "none",
    };

    /// <summary>The declared routes that are not a GET, each with the reason it may be declared (rule 7).</summary>
    private static readonly IReadOnlyDictionary<string, string> NotAGet = new Dictionary<string, string>
    {
        [$"POST {Prefix}/api/dataverse/fetch"] = "A read: the POST carries the query.",
        [$"POST {Prefix}/notifications/seen"] = "Writes only the caller's own last-seen marker, keyed by its identity; no record.",
    };

    private readonly BootedBff _booted;

    public ExternalRootTypesDeclarationTests(BootedBff booted) => _booted = booted;

    [Fact(DisplayName = "#4817: the endpoints that declare their root types are the reviewed list (Development and Production boots)")]
    public void TheDeclaredEndpoints_AreTheReviewedList()
    {
        foreach (var app in new[] { _booted.Development, _booted.Production })
        {
            Assert.Equal(Reviewed.Select(e => $"{e.Key}: {e.Value}").Order(StringComparer.Ordinal), Declared(app.Endpoints));
        }
    }

    [Fact(DisplayName = "#4817: no write route declares its root types, except the listed ones")]
    public void NoWriteRoute_IsDeclared()
    {
        var notGet = Reviewed.Keys.Where(route => !route.StartsWith("GET ", StringComparison.Ordinal));

        Assert.Equal(NotAGet.Keys.Order(StringComparer.Ordinal), notGet.Order(StringComparer.Ordinal));
        Assert.All(NotAGet.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact(DisplayName = "#4817 must-fire: a new declaration, a changed one and a second one on a route each change the list")]
    public void TheList_ShowsEachDeclaration()
    {
        var projects = RootTypesReadMetadata.ForRoute(RootTypesNeeded.Of(ExternalRootTypes.Of(ExternalGrantRootType.Project)));
        var none = RootTypesReadMetadata.ForRoute(RootTypesNeeded.None);

        Assert.Equal(
            new[] { "GET /a: Project", "GET /b: none, Project", "POST /c: none" },
            Declared(new[]
            {
                Endpoint("GET", "/a", projects), Endpoint("GET", "/b", none, projects), Endpoint("POST", "/c", none), Endpoint("GET", "/d"),
            }));
    }

    /// <summary>"METHOD /pattern: what it declares", sorted, for every endpoint of the application that declares.</summary>
    private static IReadOnlyList<string> Declared(IEnumerable<RouteEndpoint> endpoints) => endpoints
        .Select(e => (Endpoint: e, Declarations: e.Metadata.GetOrderedMetadata<RootTypesReadMetadata>()))
        .Where(e => e.Declarations.Count > 0)
        .Select(e =>
            $"{string.Join(",", e.Endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? Array.Empty<string>())} "
            + $"/{e.Endpoint.RoutePattern.RawText?.TrimStart('~', '/')}: {string.Join(", ", e.Declarations.Select(d => d.Description))}")
        .Order(StringComparer.Ordinal)
        .ToList();

    private static RouteEndpoint Endpoint(string method, string pattern, params object[] metadata) => new(
        _ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), order: 0,
        new EndpointMetadataCollection(metadata.Append(new HttpMethodMetadata(new[] { method }))), pattern);
}
