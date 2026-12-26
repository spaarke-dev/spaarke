using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: every route under <c>/api/ip</c> is for internal users only. Each of its route groups carries the ONE shared filter
/// (<c>AddEndpointFilter(RequireInternalCallerAsync)</c>, Api/Rules/RulesFieldOutcomesEndpoints.cs), so a route added to a group has it too. The routes are found
/// by the scan of the whole BFF source, not from a list: a new route or group without the filter fails here, in whatever file it is mapped.
/// </summary>
/// <remarks>There is no allow-list. The filter is asked for on a GROUP: on a single route it would leave the next route of that group without it. What the filter
/// answers is proven by the contract tests of the five groups (an external caller is 403 and nothing is read).</remarks>
public partial class RouteAuthorizationGuardTests
{
    private const string IpPrefix = "/api/ip";
    private const string InternalCallerForm = "AddEndpointFilter(RequireInternalCallerAsync)";

    /// <summary>The five endpoint files under <c>/api/ip</c> and how many routes each maps today: that the scan finds them, not what it may find.</summary>
    private static readonly IReadOnlyDictionary<string, int> KnownIpRoutes = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Api/Ip/IpEndpoints.cs"] = 12,
        ["Api/Ip/IpAdminEndpoints.cs"] = 6,
        ["Api/Ip/IpFactEndpoints.cs"] = 1,
        ["Api/Ip/IpFamilyWizardEndpoints.cs"] = 2,
        ["Api/Ip/IpLookupEndpoints.cs"] = 4,
    };

    private static bool IsUnderIp(string path)
    {
        var rooted = "/" + path.Trim().TrimStart('/');
        return rooted.Equals(IpPrefix, StringComparison.OrdinalIgnoreCase) || rooted.StartsWith(IpPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A route under <c>/api/ip</c>, or a registration whose full path the scan cannot establish in the IP folder or with an IP path of its own.</summary>
    private static bool IsIpRoute(RouteRegistration route) =>
        route.Unparseable || route.Unbound
            ? route.File.StartsWith("Api/Ip/", StringComparison.Ordinal) || IsUnderIp(route.RouteLiteral)
            : IsUnderIp(route.Key[(route.Key.IndexOf(' ') + 1)..]);

    /// <summary>Every IP route that is not in a group with the internal-user filter.</summary>
    private static List<string> InternalIpViolations(IEnumerable<RouteRegistration> routes) => routes
        .Where(IsIpRoute)
        .Where(r => r.Unparseable || r.Unbound || !r.Groups.Any(g => g.Chain.Any(c => c.Form == InternalCallerForm)))
        .Select(r => $"{r.Key} ({r.File}:{r.Line}): " + (r.Unparseable || r.Unbound
            ? "the scan cannot establish its path and groups"
            : $"no group of it carries .{InternalCallerForm}"))
        .ToList();

    [Fact(DisplayName = "IP: every route under /api/ip is in a group for internal users only")]
    public void Ip_EveryRoute_IsInAnInternalUsersOnlyGroup()
    {
        var found = Real.Routes.Where(IsIpRoute).ToList();
        foreach (var (file, count) in KnownIpRoutes)
        {
            Assert.True(found.Count(r => r.File == file) >= count, $"the scan finds fewer than the {count} routes of {file}: it proves nothing about the missing ones");
        }

        var violations = InternalIpViolations(Real.Routes);
        Assert.True(violations.Count == 0,
            "Every /api/ip route is for internal users only. Put the route in a group that carries ." + InternalCallerForm + ":\n" + string.Join("\n", violations));
    }

    /// <summary>The guard matches the filter by name, so the name has to mean the one shared filter.</summary>
    [Fact(DisplayName = "IP: the internal-user filter has one declaration in the BFF")]
    public void Ip_TheInternalUserFilter_HasOneDeclaration()
    {
        var declared = Real.Set.Units.Where(u => u.Methods.Any(m => m.Name == "RequireInternalCallerAsync")).Select(u => u.Path).ToList();
        Assert.Equal(new[] { "Api/Rules/RulesFieldOutcomesEndpoints.cs" }, declared);
    }

    // ---- Controls -------------------------------------------------------------------------------------------------------------------

    [Theory(DisplayName = "IP must fire: a shipped IP endpoint file without its group's filter fails on every route of that file")]
    [InlineData("Api/Ip/IpEndpoints.cs")]
    [InlineData("Api/Ip/IpAdminEndpoints.cs")]
    [InlineData("Api/Ip/IpFactEndpoints.cs")]
    [InlineData("Api/Ip/IpFamilyWizardEndpoints.cs")]
    [InlineData("Api/Ip/IpLookupEndpoints.cs")]
    public void Ip_FiresOnEachShippedFile_WithoutTheFilter_AndNotWithIt(string file)
    {
        var real = File.ReadAllText(Path.Combine(BffRoot, file.Replace('/', Path.DirectorySeparatorChar)));
        // Searched in the comment-blanked text (same offsets as the raw file), so a comment naming the filter is never what is removed.
        const string marker = "." + InternalCallerForm;
        var at = Lex(real).Text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at > 0, "the control needs the real filter call to remove");

        Assert.Empty(InternalIpViolations(ScanIpFile(file, real)));
        Assert.Equal(KnownIpRoutes[file], InternalIpViolations(ScanIpFile(file, real.Remove(at, marker.Length))).Count);
    }

    private static List<RouteRegistration> ScanIpFile(string file, string source) => ScanFixtures(new[]
    {
        (file, source),
        ("Program.cs", $"var app = builder.Build();\napp.Map{Path.GetFileNameWithoutExtension(file)}();"),
    }, file);

    [Theory(DisplayName = "IP must fire: a route or group under /api/ip without the filter on a group")]
    [InlineData("a new group", "var g = app.MapGroup(\"/api/ip/new\").RequireAuthorization();\ng.MapGet(\"/x\", X);")]
    [InlineData("a new group in another casing", "var g = app.MapGroup(\"/API/Ip/new\").RequireAuthorization();\ng.MapGet(\"/x\", X);")]
    [InlineData("a new group without a leading slash", "var g = app.MapGroup(\"api/ip/new\").RequireAuthorization();\ng.MapGet(\"/x\", X);")]
    [InlineData("a nested group", "var api = app.MapGroup(\"/api\").RequireAuthorization();\nvar g = api.MapGroup(\"/ip\");\ng.MapGet(\"/x\", X);")]
    [InlineData("the prefix itself", "var g = app.MapGroup(\"/api/ip\").RequireAuthorization();\ng.MapGet(\"\", X);")]
    [InlineData("the IP part on the route", "var g = app.MapGroup(\"/api\").RequireAuthorization();\ng.MapGet(\"/ip/x\", X);")]
    [InlineData("on the application root", "app.MapGet(\"/api/ip/x\", X).RequireAuthorization();")]
    [InlineData("the filter on the route only", "var g = app.MapGroup(\"/api/ip/new\").RequireAuthorization();\ng.MapGet(\"/x\", X).AddEndpointFilter(RequireInternalCallerAsync);")]
    [InlineData("the filter in a comment only", "var g = app.MapGroup(\"/api/ip/new\").RequireAuthorization(); // .AddEndpointFilter(RequireInternalCallerAsync)\ng.MapGet(\"/x\", X);")]
    [InlineData("another filter", "var g = app.MapGroup(\"/api/ip/new\").RequireAuthorization().AddEndpointFilter(ValidateAsync);\ng.MapGet(\"/x\", X);")]
    [InlineData("a path the scan cannot read", "app.MapGet(PathOf(1), X).RequireAuthorization();")]
    public void Ip_Fires(string what, string source)
        => Assert.True(InternalIpViolations(ScanText("Api/Ip/NewEndpoints.cs", source.Split('\n'))).Count == 1, what);

    [Fact(DisplayName = "IP must fire: a route under /api/ip that is mapped in another folder")]
    public void Ip_Fires_InWhateverFolderTheRouteIsMapped()
        => Assert.Single(InternalIpViolations(ScanText("Api/Other/OtherEndpoints.cs", new[] { "app.MapGet(\"/api/ip/x\", X).RequireAuthorization();" })));

    [Theory(DisplayName = "IP must not fire: a group with the filter, a group nested in one, and a path that is not under /api/ip")]
    [InlineData("var g = app.MapGroup(\"/api/ip/new\").RequireAuthorization().AddEndpointFilter(RequireInternalCallerAsync);\ng.MapGet(\"/x\", X);")]
    [InlineData("var g = app.MapGroup(\"/api/ip\").RequireAuthorization()\n    .AddEndpointFilter(RequireInternalCallerAsync);\nvar n = g.MapGroup(\"/new\");\nn.MapGet(\"/x\", X);")]
    [InlineData("var g = app.MapGroup(\"/api/ipsum\").RequireAuthorization();\ng.MapGet(\"/x\", X);")]
    [InlineData("var g = app.MapGroup(\"/api/reports\").RequireAuthorization();\ng.MapGet(\"/ip/x\", X);")]
    public void Ip_DoesNotFire(string source)
    {
        var routes = ScanText("Api/Other/OtherEndpoints.cs", source.Split('\n'));
        Assert.True(routes.Count == 1 && !routes[0].Unparseable && !routes[0].Unbound, "the fixture's one route is read");
        Assert.Empty(InternalIpViolations(routes));
    }
}
