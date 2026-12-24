using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// data-onboarding task 015 slice 4d-4 (uac-r2 ruling 0a.4, 2026-12-24): an assigned person or firm gives access on a project, a matter
/// and a work assignment only. A load copies those columns into events, communications and documents because they give nobody access
/// there, so the two places that turn an assignment into access cover exactly the three tables.
/// </summary>
/// <remarks>Two source readings: the tables every principal is composed for in <c>CallerPrincipalResolver.cs</c>, on both planes, and the
/// tables <c>AssignedAccessMaterializer.TryParseRootLogicalName</c> takes. Both name the tables through constants or literals; any other
/// form reads as an unknown table and fails.</remarks>
public sealed class AssignedAccessTablesGuardTests
{
    private const string Resolver = "src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/CallerPrincipalResolver.cs";
    private const string Materializer = "src/server/api/Sprk.Bff.Api/Services/ExternalAccess/AssignedAccessMaterializer.cs";

    private static readonly string[] ComposeMethods = ["ComposeAsync", "ComposeForCiamContactAsync"];

    /// <summary>The names the resolver may pass, and their tables.</summary>
    private static readonly IReadOnlyDictionary<string, string> TableConstants = new Dictionary<string, string>
    {
        ["ProjectEntity"] = "sprk_project",
        ["MatterEntity"] = "sprk_matter",
        ["WorkAssignmentEntity"] = "sprk_workassignment",
    };

    private static readonly string[] Expected = ["sprk_matter", "sprk_project", "sprk_workassignment"];

    private const string Reopens =
        "Adding a table reopens uac-r2's ruling on the assigned columns of loaded rows (spaarke-data-onboarding-r1 task 015 slice 4d-4, " +
        "0a.4): a load copies assigned people and firms into events, communications and documents because they give nobody access there. " +
        "Ask uac-r2 before changing this test.";

    [Fact(DisplayName = "4d-4: an assignment gives access on a project, a matter and a work assignment only")]
    public void AssignmentsGiveAccess_OnExactlyThreeTables()
    {
        var composed = ComposedTables(Read(Resolver));
        Assert.Equal(ComposeMethods.Order(StringComparer.Ordinal), composed.Keys.Order(StringComparer.Ordinal));
        foreach (var (method, tables) in composed)
            Assert.True(tables.SequenceEqual(Expected), $"{method} composes [{string.Join(", ", tables)}]. {Reopens}");

        var materialized = MaterializedTables(Read(Materializer));
        Assert.True(materialized.SequenceEqual(Expected), $"The materializer takes [{string.Join(", ", materialized)}]. {Reopens}");
        Assert.True(Enum.GetNames<ExternalGrantRootType>().Length == Expected.Length, $"A root type was added. {Reopens}");
        Assert.Equal(AccessibleRecordSetService.ProjectEntity, TableConstants["ProjectEntity"]);
        Assert.Equal(AccessibleRecordSetService.MatterEntity, TableConstants["MatterEntity"]);
        Assert.Equal(AccessibleRecordSetService.WorkAssignmentEntity, TableConstants["WorkAssignmentEntity"]);
    }

    [Fact(DisplayName = "4d-4 controls: a fourth table is seen in either place, in any form; the three are quiet")]
    public void Controls()
    {
        const string three = "s.ComposeAsync(p, ProjectEntity, ct); s.ComposeAsync(p, X.MatterEntity, ct); s.ComposeAsync(p, WorkAssignmentEntity, ct);";
        string[] Composed(string body) => ComposedTables("class C { void M() { " + body + " } }")["ComposeAsync"];
        Assert.Equal(Expected, Composed(three + " // s.ComposeAsync(p, EventEntity, ct);"));
        Assert.NotEqual(Expected, Composed(three + " s.ComposeAsync(p, EventEntity, ct);"));
        Assert.NotEqual(Expected, Composed(three + " s.ComposeAsync(p, \"sprk_event\", ct);"));
        Assert.NotEqual(Expected, Composed(three + " foreach (var t in tables) s.ComposeAsync(p, t, ct);"));

        string Parser(string extra) =>
            "class C { bool TryParseRootLogicalName(string n) { switch (n) { case \"sprk_project\": case \"sprk_matter\": " +
            "case \"sprk_workassignment\": return true; " + extra + " default: return false; } } }";
        Assert.Equal(Expected, MaterializedTables(Parser("")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("case \"sprk_event\": return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("case EventTable: return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("case { Length: 10 }: return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("return false", "return other")));
        Assert.Empty(MaterializedTables("class C { }"));
    }

    /// <summary>Per compose method, the tables its calls on the accessible-record set name, in ordinal order.</summary>
    private static Dictionary<string, string[]> ComposedTables(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(call => (Call: call, Name: (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText))
            // The three-argument call takes (subject, table, token); a strategy's own ComposeAsync takes no table.
            .Where(c => c.Name is not null && ComposeMethods.Contains(c.Name) && c.Call.ArgumentList.Arguments.Count == 3)
            .GroupBy(c => c.Name!)
            .ToDictionary(g => g.Key, g => g.Select(c => TableOf(c.Call.ArgumentList.Arguments[1].Expression))
                .Distinct().Order(StringComparer.Ordinal).ToArray());

    private static string TableOf(ExpressionSyntax expression)
    {
        var name = expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => expression.ToString(),
        };
        return TableConstants.TryGetValue(name, out var table) ? table : $"unknown: {name}";
    }

    /// <summary>The tables the materializer's parser takes: its literal cases, and an unknown one for any other way to answer true.</summary>
    private static string[] MaterializedTables(string source)
    {
        var parser = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .SingleOrDefault(m => m.Identifier.ValueText == "TryParseRootLogicalName");
        if (parser is null)
            return [];

        return parser.DescendantNodes().OfType<SwitchLabelSyntax>()
            .Select(label => label switch
            {
                CaseSwitchLabelSyntax { Value: LiteralExpressionSyntax literal } => literal.Token.ValueText,
                DefaultSwitchLabelSyntax { Parent: SwitchSectionSyntax { Statements: [ReturnStatementSyntax { Expression: { } answer }] } }
                    when answer.ToString() == "false" => null,
                _ => $"unknown: {label}",
            })
            .OfType<string>().Order(StringComparer.Ordinal).ToArray();
    }

    private static string Read(string path) =>
        SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, path.Replace('/', Path.DirectorySeparatorChar)));
}
