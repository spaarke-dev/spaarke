using Microsoft.CodeAnalysis;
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
/// tables <c>AssignedAccessMaterializer.TryParseRootLogicalName</c> takes. Every use of a compose method is read, through <c>.</c> or
/// <c>?.</c> and with any number of arguments, and the parser is read in one form, a switch over literal names. Any other form reads as an
/// unknown table and fails.</remarks>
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

        // Conditional access, another number of arguments, and a call or a delegate the table cannot be read from.
        Assert.NotEqual(Expected, Composed(three + " s?.ComposeAsync(p, EventEntity, ct);"));
        Assert.NotEqual(Expected, Composed(three + " x.S?.ComposeAsync(p, EventEntity, ct);"));
        Assert.NotEqual(Expected, Composed(three + " s.ComposeAsync(p, EventEntity);"));
        Assert.NotEqual(Expected, Composed(three + " s.ComposeAsync(p, EventEntity, null, ct);"));
        Assert.NotEqual(Expected, Composed(three + " s.ComposeAsync(EventEntity);"));
        Assert.NotEqual(Expected, Composed(three + " s.ComposeAsync(p, ct: ct, entityType: EventEntity);"));
        Assert.NotEqual(Expected, Composed(three + " Func<P, string, T> f = s.ComposeAsync;"));
        Assert.NotEqual(Expected, Composed(three + " ComposeAsync(p, EventEntity, ct);"));
        Assert.Equal(Expected, Composed(three.Replace("s.Compose", "s?.Compose")));
        Assert.Equal(Expected, ComposedTables(
            "class C { void M() { " + three + " ComposeAsync(s, p, null, null, ct); } static T ComposeAsync(S s, P p, string a, string b, CT ct) => null; }")
            ["ComposeAsync"]); // a strategy's own method, which holds such calls

        string Parser(string extra) =>
            "class C { bool TryParseRootLogicalName(string n, out R r) { r = default; switch (n?.Trim().ToLowerInvariant()) { " +
            "case \"sprk_project\": r = R.P; return true; case \"sprk_matter\": case \"sprk_workassignment\": return true; " + extra +
            " default: return false; } } }";
        Assert.Equal(Expected, MaterializedTables(Parser("")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("case \"sprk_event\": return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("case EventTable: return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("case { Length: 10 }: return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("return false", "return other")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("return false", "return n == \"sprk_event\"")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("default: return false; }", "} return true;")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("switch", "if (n == \"sprk_event\") return true; switch")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("n?.Trim()", "Renamed(n)")));
        Assert.NotEqual(Expected, MaterializedTables(Parser("").Replace("r = R.P; return true;", "return n.Length > 3;")));
        Assert.NotEqual(Expected, MaterializedTables(
            "class C { bool TryParseRootLogicalName(string n) => n is \"sprk_project\" or \"sprk_matter\" or \"sprk_workassignment\" or \"sprk_event\"; }"));
        Assert.NotEqual(Expected, MaterializedTables(
            "class C { bool TryParseRootLogicalName(string n) { return n switch { \"sprk_project\" => true, _ => Other(n) }; } }"));
        Assert.NotEqual(Expected, MaterializedTables(Parser("") + Parser("").Replace("class C", "class D")));
        Assert.NotEqual(Expected, MaterializedTables("class C { }"));
    }

    /// <summary>Per compose method, the tables every use of it names, in ordinal order.</summary>
    private static Dictionary<string, string[]> ComposedTables(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()
            .Where(name => ComposeMethods.Contains(name.Identifier.ValueText) && !IsItsOwnMethod(name))
            .GroupBy(name => name.Identifier.ValueText)
            .ToDictionary(g => g.Key, g => g.Select(ComposedTable).Distinct().Order(StringComparer.Ordinal).ToArray());

    /// <summary>A strategy's own method of the name, called without a receiver: it takes no table, and its body holds the calls read here.</summary>
    private static bool IsItsOwnMethod(SimpleNameSyntax name) =>
        name.Parent is InvocationExpressionSyntax
        && name.Ancestors().OfType<TypeDeclarationSyntax>().First().Members.OfType<MethodDeclarationSyntax>()
            .Any(m => m.Identifier.ValueText == name.Identifier.ValueText);

    /// <summary>The table one use names: the second argument (subject, table, token), given by position. Anything else is unknown.</summary>
    private static string ComposedTable(SimpleNameSyntax name)
    {
        var called = name.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax ? name.Parent : name;
        return called.Parent is InvocationExpressionSyntax { ArgumentList.Arguments: { Count: > 1 } arguments }
               && arguments.All(a => a.NameColon is null)
            ? TableOf(arguments[1].Expression)
            : $"unknown: {called.Parent}";
    }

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

    /// <summary>The tables the materializer's parser takes. It is read in one form: one method that sets its result, then switches over
    /// the given name; each case is a literal and answers true, the default answers false. Any other part is an unknown table.</summary>
    private static string[] MaterializedTables(string source)
    {
        var parsers = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => m.Identifier.ValueText == "TryParseRootLogicalName").ToList();
        if (parsers is not [{ Body: { } body } parser] || body.Statements.Count(s => s is SwitchStatementSyntax) != 1)
            return ["unknown: the parser is not one method with one switch"];

        static bool Answers(SyntaxList<StatementSyntax> statements, string answer) =>
            statements.LastOrDefault() is ReturnStatementSyntax { Expression: { } value } && value.ToString() == answer
            && statements.SkipLast(1).All(IsAssignment);

        static bool IsAssignment(StatementSyntax statement) =>
            statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Left: IdentifierNameSyntax } };

        IEnumerable<string?> Read(StatementSyntax statement) => statement switch
        {
            SwitchStatementSyntax over when IsTheGivenName(over.Expression, parser) => over.Sections.SelectMany(section => section.Labels.Select(label =>
                label switch
                {
                    CaseSwitchLabelSyntax { Value: LiteralExpressionSyntax literal } when Answers(section.Statements, "true") => literal.Token.ValueText,
                    DefaultSwitchLabelSyntax when Answers(section.Statements, "false") => null,
                    _ => $"unknown: {label}",
                })),
            _ when IsAssignment(statement) => [],
            _ => [$"unknown: {statement}"],
        };

        return body.Statements.SelectMany(Read).OfType<string>().Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>The parser's first parameter as given, trimmed and in lower case at most.</summary>
    private static bool IsTheGivenName(ExpressionSyntax over, MethodDeclarationSyntax parser)
    {
        var text = over.ToString().Replace("?.", ".").Replace(".Trim()", "").Replace(".ToLowerInvariant()", "");
        return parser.ParameterList.Parameters.FirstOrDefault()?.Identifier.ValueText == text;
    }

    private static string Read(string path) =>
        SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, path.Replace('/', Path.DirectorySeparatorChar)));
}
