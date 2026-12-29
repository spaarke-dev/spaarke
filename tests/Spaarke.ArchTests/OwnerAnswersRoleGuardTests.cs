using System.Security.Claims;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sprk.Bff.Api.Api.Filters;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 015 slice 4e-2: the app role of the owner-answers route opens that route and, since task 035, the
/// person-answers route, and no other. The filter that accepts it is attached to these two, no other code uses the filter, and it admits by the app-only token test, which refuses a delegated token.
/// </summary>
/// <remarks>The role is the subject here, not the token: a route that asks only for a signed-in caller authenticates it like any other.
/// Reads the syntax of <c>src/server/api/Sprk.Bff.Api</c>, and asks the token test itself. Not seen: a role name built from
/// parts, and reflection. Enforced by: this guard (ArchTests in CI and the Stop hook).</remarks>
public class OwnerAnswersRoleGuardTests
{
    private const string Role = OwnerAnswersAuthorizationFilter.AppRoleValue;
    private const string Filter = "OwnerAnswersAuthorizationFilter";
    private const string Attach = "Add" + Filter;
    private const string Extensions = Filter + "Extensions";
    private const string FilterFile = "src/server/api/Sprk.Bff.Api/Api/Filters/OwnerAnswersAuthorizationFilter.cs";
    private const string RouteFile = "src/server/api/Sprk.Bff.Api/Api/Onboarding/OwnerAnswersEndpoints.cs";
    private const string Route = "/api/onboarding/batches/{batchId:guid}/owner-answers";
    private const string PersonRouteFile = "src/server/api/Sprk.Bff.Api/Api/Onboarding/PersonAnswersEndpoints.cs";
    private const string RatePolicyFile = "src/server/api/Sprk.Bff.Api/Infrastructure/DI/RateLimitingModule.cs";
    private const string PersonRoute = "/api/onboarding/batches/{batchId:guid}/person-answers";

    private static SyntaxNode Parse(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();

    /// <summary>Whether the source names the role: its text, or the filter's constant, by any reference.</summary>
    internal static bool NamesTheRole(string source) => Parse(source).DescendantTokens().Any(token =>
        token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
            or SyntaxKind.InterpolatedStringTextToken && token.ValueText.Contains(Role, StringComparison.OrdinalIgnoreCase)
        || token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == "AppRoleValue" && token.Parent?.Parent is MemberAccessExpressionSyntax access
           && access.Expression.ToString().Split('.').Last() == Filter
        || token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == Filter
           && token.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null);

    /// <summary>The path of every map call the filter is attached to; "(no path)" for a group, for an attachment not on a map call, and
    /// for any other use of the filter as a type (created, resolved from services, derived from). In the filter's own file its extension
    /// method creates it.</summary>
    internal static IEnumerable<string> RoutesWithTheFilter(string source, bool isFilterFile = false) => Parse(source).DescendantNodes()
        .OfType<SimpleNameSyntax>()
        .Where(name => (name.Identifier.ValueText == Attach || IsTheFilterAsAType(name))
                       && !(isFilterFile && name.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText == Attach))
        .Select(name => (name.FirstAncestorOrSelf<MemberAccessExpressionSyntax>()?.Expression.DescendantNodesAndSelf() ?? [])
            .OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapPost" or "MapGet" or "MapPut" or "MapPatch" or "MapDelete" })
            .Select(call => (call.ArgumentList.Arguments.FirstOrDefault()?.Expression as LiteralExpressionSyntax)?.Token.ValueText)
            .FirstOrDefault() ?? "(no path)");

    /// <summary>Whether the name is the filter used as a type: not the receiver of one of its static members, a <c>nameof</c>, a logger's
    /// category, or a using directive (<see cref="NamesTheRole"/> reports that).</summary>
    private static bool IsTheFilterAsAType(SimpleNameSyntax name)
    {
        if (name.Identifier.ValueText != Filter || name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null)
            return false;

        SyntaxNode whole = name.Parent is MemberAccessExpressionSyntax qualified && qualified.Name == name ? qualified : name;
        return !(whole.Parent is MemberAccessExpressionSyntax access && access.Expression == whole)
               && whole.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.Expression is not IdentifierNameSyntax { Identifier.ValueText: "nameof" }
               && whole.FirstAncestorOrSelf<GenericNameSyntax>() is not { Identifier.ValueText: "ILogger" };
    }

    /// <summary>
    /// Every use, in <paramref name="file"/>, of a static member of the filter or of its registration class that is not allowed there. In
    /// the filter's own file everything is. Elsewhere, only the route's own endpoint file may use any, and only these three:
    /// <list type="bullet">
    /// <item><c>CallerOf</c>: the route compares the admitted identity with the one that claimed the batch.</item>
    /// <item><c>Unavailable</c>: the route's one 503.</item>
    /// <item>The registration extension, which attaches the filter (<see cref="RoutesWithTheFilter"/> pins to which route).</item>
    /// </list>
    /// The person-answers route's file may use the last one only: its gate is the owner-answers file's. The rate policies' file may use
    /// <c>ImportApplicationOf</c> only: it names a rate partition and admits nobody.
    /// <c>AppRoleValue</c> is not on the list: nothing outside the filter's file needs it. A <c>nameof</c> of the filter itself and a
    /// logger's category use no member. A using directive that opens the registration class is reported, since its members then have no
    /// receiver; <see cref="NamesTheRole"/> reports one that names the filter.
    /// </summary>
    internal static IEnumerable<string> MembersNotAllowed(string source, string file)
    {
        if (file == FilterFile)
            return [];

        string[] allowed = file switch
        {
            RouteFile => [$"{Filter}.CallerOf", $"{Filter}.Unavailable", $"{Extensions}.{Attach}"],
            PersonRouteFile => [$"{Extensions}.{Attach}"],
            RatePolicyFile => [$"{Filter}.ImportApplicationOf"],
            _ => [],
        };
        var nodes = Parse(source).DescendantNodes().ToList();
        var members = nodes.OfType<MemberAccessExpressionSyntax>()
            .Select(access => (Receiver: LastNameOf(access.Expression), Member: access.Name.Identifier.ValueText))
            .Where(use => use.Receiver is Filter or Extensions)
            .Select(use => $"{use.Receiver}.{use.Member}");
        var opened = nodes.OfType<UsingDirectiveSyntax>()
            .Where(directive => directive.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && t.ValueText == Extensions))
            .Select(_ => $"using {Extensions}");
        return members.Concat(opened).Except(allowed).ToList();
    }

    /// <summary>The last name of a receiver, whatever namespace or alias qualifies it.</summary>
    private static string? LastNameOf(ExpressionSyntax receiver) => receiver switch
    {
        SimpleNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax qualified => qualified.Name.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => null,
    };

    /// <summary>Whether the filter admits only through the app-only token test, asked for its own role and nothing before it.</summary>
    internal static bool AdmitsByTheAppOnlyTest(string source)
    {
        var invoke = Parse(source).DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.ValueText == Filter)
            ?.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == "InvokeAsync");
        var refusal = invoke?.Body?.Statements.OfType<IfStatementSyntax>().FirstOrDefault(statement =>
            statement.Condition is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression, Operand: InvocationExpressionSyntax call }
            && call.Expression.ToString() == "AppOnlyRoleToken.IsAdmitted"
            && call.ArgumentList.Arguments is [.., { Expression: IdentifierNameSyntax { Identifier.ValueText: "AppRoleValue" } }]
            && statement.Statement.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().Any());
        var next = invoke?.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(c => c.Expression.ToString() == "next").ToList();
        return refusal is not null && next is [var only] && only.SpanStart > refusal.Span.End;
    }

    private static List<(string File, string Text)> Sources() => SourceScan.ServerSourceFiles()
        .Select(file => (File: SourceScan.Relative(file).Replace('\\', '/'), Text: SourceScan.ReadText(file)))
        .Where(s => s.Text.Contains(Role, StringComparison.OrdinalIgnoreCase) || s.Text.Contains(Filter, StringComparison.Ordinal))
        .ToList();

    [Fact(DisplayName = "Slice 4e-2: only the owner-answers filter names the owner-answers app role")]
    public void OnlyTheFilter_NamesTheRole() =>
        Assert.Equal([FilterFile], Sources().Where(s => NamesTheRole(s.Text)).Select(s => s.File));

    [Fact(DisplayName = "Slice 4e-2: the owner-answers filter is attached to the owner-answers and person-answers routes and to no other")]
    public void TheFilter_IsOnTheTwoRoutes() =>
        Assert.Equal(
            [$"{RouteFile}: {Route}", $"{PersonRouteFile}: {PersonRoute}"],
            Sources().SelectMany(s => RoutesWithTheFilter(s.Text, s.File == FilterFile).Select(route => $"{s.File}: {route}")).Order(StringComparer.Ordinal));

    [Fact(DisplayName = "Slice 4e-2: only the two routes use the filter's members, and only the ones they need")]
    public void OnlyTheRoutes_UseTheFiltersMembers() =>
        Assert.Empty(Sources().SelectMany(s => MembersNotAllowed(s.Text, s.File).Select(member => $"{s.File}: {member}")));

    [Fact(DisplayName = "Slice 4e-2: the owner-answers filter admits by the app-only token test alone")]
    public void TheFilter_AdmitsByTheAppOnlyTest() =>
        Assert.True(AdmitsByTheAppOnlyTest(SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, FilterFile))));

    [Theory(DisplayName = "Slice 4e-2: the token test refuses every token that acts for a person, the role included")]
    [InlineData(true, "idtyp", "app")]
    [InlineData(true, "idtyp", null)]
    [InlineData(false, "idtyp", "user")]
    [InlineData(false, "scp", "user_impersonation")]
    [InlineData(false, "http://schemas.microsoft.com/identity/claims/scope", "user_impersonation")]
    public void ADelegatedToken_IsRefused(bool admitted, string claim, string? value)
    {
        List<Claim> claims = [new("tid", "t"), new("aud", "api://c"), new("roles", Role)];
        if (value is not null)
            claims.Add(new Claim(claim, value));

        Assert.Equal(admitted, AppOnlyRoleToken.IsAdmitted(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), "t", "c", Role));
    }

    [Fact(DisplayName = "Slice 4e-2 guard controls: what must and must not fire")]
    public void Controls()
    {
        // Names the role.
        Assert.True(NamesTheRole("class A { const string R = \"Onboarding.OwnerAnswers\"; }"));
        Assert.True(NamesTheRole("class A { bool M(P u) => u.IsInRole(OwnerAnswersAuthorizationFilter.AppRoleValue); }"));
        Assert.True(NamesTheRole("class A { bool M(P u) => u.IsInRole(Filters.OwnerAnswersAuthorizationFilter.AppRoleValue); }"));
        Assert.True(NamesTheRole("using static Sprk.Bff.Api.Api.Filters.OwnerAnswersAuthorizationFilter; class A { }"));
        Assert.True(NamesTheRole("class A { string R(string x) => $\"{x},Onboarding.OwnerAnswers\"; }"));
        // Does not: a comment, another filter's constant, another member of this one.
        Assert.False(NamesTheRole("/// <summary>Onboarding.OwnerAnswers</summary>\nclass A { } // Onboarding.OwnerAnswers"));
        Assert.False(NamesTheRole("class A { string R = KeylessProofAuthorizationFilter.AppRoleValue; }"));
        Assert.False(NamesTheRole("class A { object R(H h) => OwnerAnswersAuthorizationFilter.CallerOf(h); }"));

        // Attached.
        string Body(string statement) => $"class E {{ void Map(IEndpointRouteBuilder app) {{ {statement} }} }}";
        Assert.Equal(["/a"], RoutesWithTheFilter(Body("app.MapGet(\"/a\", H).RequireAuthorization().AddOwnerAnswersAuthorizationFilter();")));
        Assert.Equal(["/a"], RoutesWithTheFilter(Body("app.MapPost(\"/a\", H).AddEndpointFilter<OwnerAnswersAuthorizationFilter>();")));
        Assert.Equal(["(no path)"], RoutesWithTheFilter(Body("app.MapGroup(\"/a\").AddOwnerAnswersAuthorizationFilter();")));
        Assert.Equal(["/a", "/b"], RoutesWithTheFilter(Body(
            "app.MapGet(\"/a\", H).AddOwnerAnswersAuthorizationFilter(); app.MapGet(\"/b\", H).AddOwnerAnswersAuthorizationFilter();")));
        // Not attached: another filter, a comment, the extension method's own declaration.
        Assert.Empty(RoutesWithTheFilter(Body("app.MapGet(\"/a\", H).AddKeylessProofAuthorizationFilter(); // AddOwnerAnswersAuthorizationFilter()")));
        Assert.Empty(RoutesWithTheFilter("class E { static T AddOwnerAnswersAuthorizationFilter<T>(T b) => b; }"));

        // Created or resolved outside its own file, however it is written.
        foreach (var use in new[]
                 {
                     "app.MapGet(\"/a\", H).AddEndpointFilter(new OwnerAnswersAuthorizationFilter(d, c, l));",
                     "app.MapGet(\"/a\", H).AddEndpointFilter((c, n) => new Filters.OwnerAnswersAuthorizationFilter(d, x, l).InvokeAsync(c, n));",
                     "OwnerAnswersAuthorizationFilter f = new(d, c, l);",
                     "app.MapGet(\"/a\", H).AddEndpointFilter(ActivatorUtilities.CreateInstance<OwnerAnswersAuthorizationFilter>(s));",
                     "var f = ActivatorUtilities.CreateInstance(s, typeof(OwnerAnswersAuthorizationFilter));",
                     "var f = s.GetRequiredService<OwnerAnswersAuthorizationFilter>();",
                     "var f = s.GetService(typeof(Sprk.Bff.Api.Api.Filters.OwnerAnswersAuthorizationFilter));",
                     "services.AddScoped<OwnerAnswersAuthorizationFilter>();",
                 })
        {
            Assert.Equal(["(no path)"], RoutesWithTheFilter(Body(use)));
        }

        Assert.Equal(["(no path)"], RoutesWithTheFilter("class Other : OwnerAnswersAuthorizationFilter { }"));
        const string extension =
            "static class X { static T AddOwnerAnswersAuthorizationFilter<T>(T b) => b.AddEndpointFilter(new OwnerAnswersAuthorizationFilter(l)); }";
        Assert.Single(RoutesWithTheFilter(extension));
        // Not a creation: its own extension method in its own file, its static members, its name, a logger's category, another filter.
        Assert.Empty(RoutesWithTheFilter(extension, isFilterFile: true));
        Assert.Single(RoutesWithTheFilter(Body("var f = new OwnerAnswersAuthorizationFilter(d, c, l);"), isFilterFile: true));
        foreach (var other in new[]
                 {
                     "var c = OwnerAnswersAuthorizationFilter.CallerOf(h);",
                     "return Filters.OwnerAnswersAuthorizationFilter.Unavailable(h);",
                     "var n = nameof(OwnerAnswersAuthorizationFilter);",
                     "var l = s.GetRequiredService<ILogger<OwnerAnswersAuthorizationFilter>>();",
                     "app.MapGet(\"/a\", H).AddEndpointFilter(new KeylessProofAuthorizationFilter(l));",
                 })
        {
            Assert.Empty(RoutesWithTheFilter(Body(other)));
        }

        // Members: fires on a helper of the filter called from another filter, in every way to write it, and on the route's own
        // members used elsewhere or others used by the route.
        const string keyless = "src/server/api/Sprk.Bff.Api/Api/Filters/KeylessProofAuthorizationFilter.cs";
        string KeylessCalling(string call) =>
            $"class KeylessProofAuthorizationFilter {{ static bool IsAdmitted(P u, string t, string c) => Test(u, t, c) || {call}; }}";
        foreach (var call in new[]
                 {
                     "OwnerAnswersAuthorizationFilter.Admits(u, t, c)", "Filters.OwnerAnswersAuthorizationFilter.Admits(u, t, c)",
                     "global::Sprk.Bff.Api.Api.Filters.OwnerAnswersAuthorizationFilter.Admits(u, t, c)", "u.Is(OwnerAnswersAuthorizationFilter.Admits)",
                 })
        {
            Assert.Equal(["OwnerAnswersAuthorizationFilter.Admits"], MembersNotAllowed(KeylessCalling(call), keyless));
        }

        Assert.Equal(["OwnerAnswersAuthorizationFilterExtensions.Admits"],
            MembersNotAllowed(KeylessCalling("OwnerAnswersAuthorizationFilterExtensions.Admits(u, t, c)"), keyless));
        Assert.Equal(["using OwnerAnswersAuthorizationFilterExtensions"],
            MembersNotAllowed("using static Sprk.Bff.Api.Api.Filters.OwnerAnswersAuthorizationFilterExtensions; " + KeylessCalling("Admits(u, t, c)"), keyless));
        foreach (var member in new[] { "CallerOf", "Unavailable" })
        {
            var use = Body($"var x = OwnerAnswersAuthorizationFilter.{member}(h);");
            Assert.Single(MembersNotAllowed(use, keyless));
            Assert.Single(MembersNotAllowed(use, PersonRouteFile));
            Assert.Empty(MembersNotAllowed(use, RouteFile));
        }

        var partition = Body("var x = OwnerAnswersAuthorizationFilter.ImportApplicationOf(h);");
        Assert.Empty(MembersNotAllowed(partition, RatePolicyFile));
        foreach (var file in new[] { keyless, RouteFile, PersonRouteFile })
            Assert.Single(MembersNotAllowed(partition, file));
        foreach (var member in new[] { "CallerOf", "Unavailable", "AppRoleValue" })
            Assert.Single(MembersNotAllowed(Body($"var x = OwnerAnswersAuthorizationFilter.{member};"), RatePolicyFile));

        Assert.Single(MembersNotAllowed(Body("var x = OwnerAnswersAuthorizationFilter.Admits(u, t, c);"), RouteFile));
        Assert.Single(MembersNotAllowed(Body("var x = OwnerAnswersAuthorizationFilter.AppRoleValue;"), RouteFile));
        // Not: the filter's own file, another filter's member, a comment, a name, a logger's category, the route's registration.
        Assert.Empty(MembersNotAllowed(Body("var x = OwnerAnswersAuthorizationFilter.AppRoleValue;"), FilterFile));
        foreach (var other in new[]
                 {
                     "var x = KeylessProofAuthorizationFilter.IsAdmitted(u, t, c);",
                     "Go(); // OwnerAnswersAuthorizationFilter.Admits(u, t, c)",
                     "var n = nameof(OwnerAnswersAuthorizationFilter);",
                     "var l = s.GetRequiredService<ILogger<OwnerAnswersAuthorizationFilter>>();",
                 })
        {
            Assert.Empty(MembersNotAllowed(Body(other), keyless));
        }

        foreach (var file in new[] { RouteFile, PersonRouteFile })
        {
            Assert.Empty(MembersNotAllowed(Body("app.MapPost(\"/a\", H).AddOwnerAnswersAuthorizationFilter();"), file));
            Assert.Empty(MembersNotAllowed(Body("OwnerAnswersAuthorizationFilterExtensions.AddOwnerAnswersAuthorizationFilter(route);"), file));
        }

        // Admits by the app-only test.
        string FilterOf(string body) => $"class OwnerAnswersAuthorizationFilter {{ async ValueTask<object> InvokeAsync(C c, D next) {{ {body} }} }}";
        const string test = "if (!AppOnlyRoleToken.IsAdmitted(u, t, c, AppRoleValue)) { return No(); }";
        Assert.True(AdmitsByTheAppOnlyTest(FilterOf($"{test} return await next(c);")));
        Assert.False(AdmitsByTheAppOnlyTest(FilterOf($"if (u.IsInRole(AppRoleValue)) return await next(c); {test} return await next(c);")));
        Assert.False(AdmitsByTheAppOnlyTest(FilterOf("if (!u.IsInRole(AppRoleValue)) { return No(); } return await next(c);")));
        Assert.False(AdmitsByTheAppOnlyTest(FilterOf("if (!AppOnlyRoleToken.IsAdmitted(u, t, c, Other)) { return No(); } return await next(c);")));
        Assert.False(AdmitsByTheAppOnlyTest(FilterOf("if (!AppOnlyRoleToken.IsAdmitted(u, t, c, AppRoleValue)) { Log(); } return await next(c);")));
    }
}
