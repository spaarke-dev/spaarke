using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 166 step 2 (reviewed by uac-r2): two reuses that belong to one route,
/// <c>PATCH /api/communications/{id}/filing</c>, and where each may be used.
/// <list type="number">
/// <item><c>DeferredFamilyWalks</c> (a document shared with nobody waits for the email's family walk) is built once, by
/// <c>CommunicationEndpoints.RefileCommunicationAsync</c>, which also walks what is left in a <c>finally</c>. A builder that does
/// not would leave documents without a walk.</item>
/// <item>The comparison of an owner with the Secure Record owner team a request already FOUND
/// (<c>IsFoundSecureOwnerTeamAsync</c>, <c>IsOwnedByFoundSecureTeamAsync</c>) has the callers listed here. The reconciler's own
/// <c>Pass</c> is not one: it asks for itself.</item>
/// </list>
/// </summary>
/// <remarks>Reads the syntax of <c>src/server/**</c>. Not seen: reflection, and a method group given to a delegate under another
/// name. Enforced by: this guard (ArchTests in CI and the Stop hook).</remarks>
public class FilingRouteReuseGuardTests
{
    private const string Root = "src/server/api/Sprk.Bff.Api/";

    private static readonly string[] AllowedBuilders = [Root + "Api/CommunicationEndpoints.cs: CommunicationEndpoints.RefileCommunicationAsync"];

    private static readonly string[] AllowedComparisons =
    [
        Root + "Api/ChildRecordEndpoints.cs: ChildRecordEndpoints.UpdateAsync",
        Root + "Services/Access/SecureChildReconciler.cs: SecureChildReconciler.IsFoundSecureOwnerTeamAsync",
        Root + "Services/Access/SecureChildReconciler.cs: SecureChildReconciler.IsOwnedByFoundSecureTeamAsync",
        Root + "Services/Access/SecureChildReconciler.cs: SecureChildReconciler.LeftIsolationAsync",
        Root + "Services/Access/SecureChildReconciler.cs: SecureChildReconciler.RefileStepsAsync",
        Root + "Services/Access/SecureChildShareSynchronizer.cs: SecureChildShareSynchronizer.IsOwnedByFoundSecureTeamAsync",
        Root + "Services/Documents/DocumentRefileCore.cs: DocumentRefileCore.RefileAsync",
    ];

    private static SyntaxNode Parse(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();

    /// <summary>The type and method each construction of <c>DeferredFamilyWalks</c> is in, <c>new()</c> with that type included.</summary>
    internal static IEnumerable<string> Builders(string source) => Parse(source).DescendantNodes()
        .Where(node => node switch
        {
            ObjectCreationExpressionSyntax creation => IsCollector(creation.Type),
            ImplicitObjectCreationExpressionSyntax creation => IsCollector(
                creation.FirstAncestorOrSelf<VariableDeclarationSyntax>()?.Type
                ?? creation.FirstAncestorOrSelf<PropertyDeclarationSyntax>()?.Type
                ?? creation.FirstAncestorOrSelf<ParameterSyntax>()?.Type),
            _ => false,
        })
        .Select(Place);

    /// <summary>The type and method each mention of the comparison is in: a call, or the method handed on.</summary>
    internal static IEnumerable<string> Comparisons(string source) => Parse(source).DescendantNodes()
        .OfType<SimpleNameSyntax>()
        .Where(name => name.Identifier.ValueText is "IsFoundSecureOwnerTeamAsync" or "IsOwnedByFoundSecureTeamAsync"
                       && !name.Ancestors().Any(a => a is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }))
        .Select(Place);

    private static bool IsCollector(TypeSyntax? type) => type switch
    {
        NullableTypeSyntax nullable => IsCollector(nullable.ElementType),
        QualifiedNameSyntax qualified => IsCollector(qualified.Right),
        SimpleNameSyntax name => name.Identifier.ValueText == "DeferredFamilyWalks",
        _ => false,
    };

    private static string Place(SyntaxNode node) =>
        string.Join('.', node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText)
            .Append(node.Ancestors().OfType<MethodDeclarationSyntax>().LastOrDefault()?.Identifier.ValueText ?? "(member)"));

    private static List<string> Places(string text, Func<string, IEnumerable<string>> read) => SourceScan.ServerSourceFiles()
        .Select(file => (File: SourceScan.Relative(file).Replace('\\', '/'), Text: SourceScan.ReadText(file)))
        .Where(s => s.Text.Contains(text, StringComparison.Ordinal))
        .SelectMany(s => read(s.Text).Select(place => $"{s.File}: {place}"))
        .Order(StringComparer.Ordinal)
        .ToList();

    [Fact(DisplayName = "Task 166: only the filing route builds a DeferredFamilyWalks")]
    public void OnlyTheFilingRoute_BuildsTheDeferredWalks() =>
        Assert.Equal(AllowedBuilders, Places("DeferredFamilyWalks", Builders));

    [Fact(DisplayName = "Task 166 (uac-r2 B4): the comparison with a found Secure owner team has only the named callers")]
    public void TheFoundTeamComparison_HasOnlyTheNamedCallers() =>
        Assert.Equal(AllowedComparisons, Places("FoundSecure", Comparisons).Distinct());

    [Fact(DisplayName = "Task 166 guard controls: what must and must not fire")]
    public void Controls()
    {
        Assert.Equal(["A.M"], Builders("class A { void M() { var d = new DeferredFamilyWalks(); } }"));
        Assert.Equal(["A.M"], Builders("class A { void M() { Services.Access.DeferredFamilyWalks? d = new(); } }"));
        Assert.Equal(["A.(member)"], Builders("class A { DeferredFamilyWalks D { get; } = new(); }"));
        Assert.Empty(Builders("class A { void M(DeferredFamilyWalks? d = null) { var l = new List<int>(); /* new DeferredFamilyWalks() */ } }"));

        Assert.Equal(["A.Pass.Run"], Comparisons("class A { class Pass { void Run() { o.IsFoundSecureOwnerTeamAsync(t, c, ct); } } }"));
        Assert.Equal(["A.M"], Comparisons("class A { void M() { Use(o.IsOwnedByFoundSecureTeamAsync); } }"));
        Assert.Empty(Comparisons("class A { Task<bool> IsFoundSecureOwnerTeamAsync() => x; void M() { o.IsSecureOwnerTeamAsync(t, ct); } }"));
    }
}
