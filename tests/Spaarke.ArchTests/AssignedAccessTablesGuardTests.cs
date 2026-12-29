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
/// unknown table and fails. A third reading takes every file of <c>src/server</c>: whoever else asks the evaluator for a composed set is
/// pinned (<see cref="Callers"/>), with the table it asks for.</remarks>
public sealed class AssignedAccessTablesGuardTests
{
    private const string Resolver = "src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/CallerPrincipalResolver.cs";
    private const string Materializer = "src/server/api/Sprk.Bff.Api/Services/ExternalAccess/AssignedAccessMaterializer.cs";

    private const string Evaluator = "src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/AccessibleRecordSetService.cs";
    private const string Guidelines = "src/server/api/Sprk.Bff.Api/Api/ExternalAccess/BillingGuidelinesEndpoints.cs";

    /// <summary>Every use of the evaluator's compose methods in <c>src/server</c> (<c>path | method | table argument</c>), how often it is
    /// there, and why it is right. A new one is reviewed before it is added.</summary>
    private static readonly IReadOnlyDictionary<string, (int Uses, string Why)> Callers = new Dictionary<string, (int, string)>(StringComparer.Ordinal)
    {
        [$"{Resolver} | ComposeAsync | ProjectEntity"] = (1, "a workforce principal, over the three tables"),
        [$"{Resolver} | ComposeAsync | MatterEntity"] = (1, "a workforce principal, over the three tables"),
        [$"{Resolver} | ComposeAsync | WorkAssignmentEntity"] = (1, "a workforce principal, over the three tables"),
        [$"{Resolver} | ComposeForCiamContactAsync | AccessibleRecordSetService.ProjectEntity"] = (1, "a portal contact, over the three tables"),
        [$"{Resolver} | ComposeForCiamContactAsync | AccessibleRecordSetService.MatterEntity"] = (1, "a portal contact, over the three tables"),
        [$"{Resolver} | ComposeForCiamContactAsync | AccessibleRecordSetService.WorkAssignmentEntity"] = (1, "a portal contact, over the three tables"),
        [$"{Evaluator} | ComposeAsync | entityType"] = (2, "the evaluator's two questions about one record; the caller names the table"),
        [$"{Guidelines} | ComposeForCiamContactAsync | table"] = (1, "a portal contact's one record, over its CoreTables, which are the three"),
    };

    /// <summary>The types whose own <c>ComposeAsync</c> composes a whole principal: it takes no table, and its body holds the calls
    /// <see cref="ComposedTables"/> and <see cref="Uses"/> read.</summary>
    private static readonly string[] WholePrincipals =
        ["CiamContactPrincipalStrategy", "WorkforcePrincipalStrategy", "LinkedHomeUserPrincipal"];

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

    [Fact(DisplayName = "4d-4: whoever asks for a composed set of accessible records is pinned, over all of src/server")]
    public void EveryCallerOfTheEvaluator_IsPinned()
    {
        var uses = SourceScan.ServerSourceFiles()
            .Select(file => (Path: SourceScan.Relative(file).Replace('\\', '/'), Source: SourceScan.ReadText(file)))
            .Where(file => ComposeMethods.Any(file.Source.Contains))
            .SelectMany(file => Uses(file.Path, file.Source))
            .CountBy(use => use).ToDictionary(StringComparer.Ordinal);

        var added = uses.Where(use => use.Value > Callers.GetValueOrDefault(use.Key).Uses).Select(use => use.Key).Order(StringComparer.Ordinal).ToArray();
        Assert.True(added.Length == 0, $"New callers of the accessible-record evaluator: {string.Join("; ", added)}. {Reopens}");
        var gone = Callers.Where(pin => pin.Value.Uses > uses.GetValueOrDefault(pin.Key)).Select(pin => pin.Key).ToArray();
        Assert.True(gone.Length == 0, $"Pinned callers that are gone; take them out: {string.Join("; ", gone)}.");
        Assert.True(TablesNamedBy(Read(Guidelines), "CoreTables").SequenceEqual(Expected), $"The guidelines' CoreTables changed. {Reopens}");
    }

    [Fact(DisplayName = "4d-4 controls: a new caller is seen in any file and form; a method of the same name elsewhere is quiet")]
    public void CallerControls()
    {
        static string[] Of(string body, string members = "") => Uses("x.cs", "class C { void M() { " + body + " } " + members + " }").ToArray();

        // Must fire.
        Assert.Equal(new[] { "x.cs | ComposeForCiamContactAsync | EventEntity" }, Of("_accessible.ComposeForCiamContactAsync(id, EventEntity, ct);"));
        Assert.Equal(new[] { "x.cs | ComposeAsync | \"sprk_event\"" }, Of("set?.ComposeAsync(p, \"sprk_event\", ct);"));
        Assert.Equal(new[] { "x.cs | ComposeAsync | table" }, Of("foreach (var table in all) await x.Set.ComposeAsync(p, table, ct);"));
        Assert.Single(Of("Func<P, string, CT, T> f = _accessible.ComposeForCiamContactAsync;"));
        Assert.Single(Of("Func<P, string, CT, T> f = _accessible.ComposeAsync;"));
        Assert.Single(Of("ComposeAsync(p, EventEntity, ct);")); // no method of the type's own
        Assert.Single(Of("_accessible.ComposeAsync(p, EventEntity, ct);", "Task ComposeAsync(Job j) => null;")); // beside one of its own
        Assert.Single(Uses(Evaluator, "class AccessibleRecordSetService { Task ComposeAsync(P p, string t, CT ct) => null; void M() { ComposeAsync(p, EventEntity, ct); } }"));
        Assert.DoesNotContain(Of("_accessible.ComposeForCiamContactAsync(id, table, ct);").Single(), Callers.Keys); // the same call in another file

        Assert.Equal(2, Of("s.ComposeAsync(p, table, ct); s.ComposeAsync(p, table, ct);").Length); // a second one beside a pinned one

        // Must not fire.
        Assert.Empty(Of("ComposeAsync(job, ct); Run(ComposeAsync);", "Task ComposeAsync(Job j, CT ct) => null;"));
        Assert.Empty(Of("WorkforcePrincipalStrategy.ComposeAsync(set, p, email, ct); CiamContactPrincipalStrategy.ComposeAsync(set, id, null, null, ct);"));
        Assert.Empty(Of("// _accessible.ComposeAsync(p, EventEntity, ct);\n var s = \"_accessible.ComposeAsync(p, EventEntity, ct)\"; ExecuteComposeAsync(x); GetForComposeAsync(x);"));

        Assert.Equal(Expected, TablesNamedBy("class C { static readonly (string, K)[] CoreTables = [(\"sprk_matter\", K.M), (\"sprk_project\", K.P), (\"sprk_workassignment\", K.W)]; }", "CoreTables"));
        Assert.NotEqual(Expected, TablesNamedBy("class C { static readonly string[] CoreTables = [\"sprk_matter\", \"sprk_project\", \"sprk_event\"]; }", "CoreTables"));
        Assert.NotEqual(Expected, TablesNamedBy("class C { static readonly string[] CoreTables = [.. Others, MatterEntity]; }", "CoreTables"));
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

    /// <summary>The uses of the evaluator's compose methods in one file, as <see cref="Callers"/> names them. Every use counts but two:
    /// a type's own method of the name called without a receiver (not the evaluator's own), and a method that composes a whole
    /// principal, named by its type.</summary>
    private static IEnumerable<string> Uses(string path, string source) =>
        from name in CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()
        where ComposeMethods.Contains(name.Identifier.ValueText)
        let called = name.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax ? name.Parent : name
        where !(called == name && path != Evaluator && ItsTypeDeclares(name))
              && !(called is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: var type } } && WholePrincipals.Contains(type))
        let table = called.Parent is InvocationExpressionSyntax { ArgumentList.Arguments: { Count: > 1 } arguments } && arguments.All(a => a.NameColon is null)
            ? arguments[1].ToString()
            : $"unknown: {called.Parent}"
        select $"{path} | {name.Identifier.ValueText} | {table}";

    private static bool ItsTypeDeclares(SimpleNameSyntax name) =>
        name.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Members.OfType<MethodDeclarationSyntax>()
            .Any(m => m.Identifier.ValueText == name.Identifier.ValueText) == true;

    /// <summary>The tables a field's initializer names, by literal or by the constants above; any other name of a table is unknown.</summary>
    private static string[] TablesNamedBy(string source, string field)
    {
        var initializers = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Where(v => v.Identifier.ValueText == field).Select(v => v.Initializer?.Value).ToList();
        if (initializers is not [CollectionExpressionSyntax list])
            return ["unknown: the field is not one list"];

        return list.Elements.Select(element => element switch
        {
            ExpressionElementSyntax { Expression: TupleExpressionSyntax { Arguments: [{ Expression: { } first }, ..] } } => Named(first),
            ExpressionElementSyntax { Expression: { } only } => Named(only),
            _ => $"unknown: {element}",
        }).Order(StringComparer.Ordinal).ToArray();

        static string Named(ExpressionSyntax table) =>
            table is LiteralExpressionSyntax literal ? literal.Token.ValueText : TableOf(table);
    }

    /// <summary>A strategy's own method of the name, called without a receiver: it takes no table, and its body holds the calls read here.</summary>
    private static bool IsItsOwnMethod(SimpleNameSyntax name) =>
        name.Parent is InvocationExpressionSyntax && ItsTypeDeclares(name);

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
