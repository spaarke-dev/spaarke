using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 049 (uac-r2 DEF-45): approving and releasing an import batch are a person's decisions, taken in the BFF.
/// No code of the onboarding job (<c>src/server/services/Sprk.Onboarding.Job</c>) moves a batch to Approved or to Released. The job may
/// read both statuses.
/// </summary>
/// <remarks>
/// <para><b>Signal.</b> A scan of the syntax tree of every job source file. Approved and Released, named through
/// <see cref="ImportBatchStatus"/> or by option value (a number, or a string that holds it), may stand only where they are read: beside a
/// comparison operator, in a pattern, or as a case label. Anywhere else is a finding. So that no other spelling passes unread, the target of a <c>TransitionAsync</c>
/// call and a value given to the status column must state a status (an enum member, a number, or a conditional of those), and the enum is
/// not imported by <c>using static</c> or an alias.</para>
/// <para><b>Known limits.</b> Source of the job only: a move made inside a shared library method the job calls is that library's. A status
/// column whose name is built at run time is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class OnboardingJobStatusWriteGuardTests
{
    private const string EnumName = nameof(ImportBatchStatus);

    private static readonly string[] Barred = [nameof(ImportBatchStatus.Approved), nameof(ImportBatchStatus.Released)];
    private static readonly int[] BarredValues = [(int)ImportBatchStatus.Approved, (int)ImportBatchStatus.Released];

    /// <summary>The findings in one source file: each "line N: reason".</summary>
    internal static List<string> Findings(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
        var findings = new List<string>();
        void Add(SyntaxNode node, string reason) =>
            findings.Add($"line {node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {reason}");

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case MemberAccessExpressionSyntax member when IsStatus(member, out var name) && Barred.Contains(name) && !IsRead(member):
                    Add(member, $"{name} used outside a comparison");
                    break;
                case LiteralExpressionSyntax { Token.Value: int number } literal when BarredValues.Contains(number) && !IsRead(literal):
                    Add(literal, $"the option value {number} used outside a comparison");
                    break;
                case LiteralExpressionSyntax { Token.Value: string text } literal when HoldsBarredValue(text) && !IsRead(literal):
                    Add(literal, "a string that holds the option value of Approved or Released");
                    break;
                case InterpolatedStringTextSyntax text when HoldsBarredValue(text.TextToken.ValueText):
                    Add(text, "a string that holds the option value of Approved or Released");
                    break;
                case UsingDirectiveSyntax { NamespaceOrType: { } type } directive
                    when (directive.StaticKeyword != default || directive.Alias is not null) && LastName(type) == EnumName:
                    Add(directive, $"{EnumName} imported by using static or an alias");
                    break;
                case InvocationExpressionSyntax call when LastName(call.Expression) == "TransitionAsync" && !StatesAStatus(TargetOf(call)):
                    Add(call, "a TransitionAsync target that states no status");
                    break;
            }

            if (node is AnonymousObjectMemberDeclaratorSyntax property && NamesTheStatusColumn(property) && !StatesAStatus(property.Expression))
            {
                Add(property, "a value of the status column that states no status");
            }

            if (node is ExpressionSyntax column && NamesTheStatusColumn(column) && ValueGivenTo(column) is { } value && !StatesAStatus(value))
            {
                Add(column, "a value of the status column that states no status");
            }
        }

        return findings;
    }

    private static bool HoldsBarredValue(string text) => BarredValues.Any(v => text.Contains(v.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));

    private static string? LastName(SyntaxNode node) => node switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => null,
    };

    private static bool IsStatus(ExpressionSyntax expression, out string name)
    {
        name = string.Empty;
        if (expression is not MemberAccessExpressionSyntax member || LastName(member.Expression) != EnumName)
        {
            return false;
        }

        name = member.Name.Identifier.ValueText;
        return true;
    }

    /// <summary>Beside a comparison operator, in a pattern, or a case label.</summary>
    private static bool IsRead(ExpressionSyntax expression)
    {
        SyntaxNode node = expression;
        while (node.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
        {
            node = node.Parent;
        }

        return node.Parent is ConstantPatternSyntax or RelationalPatternSyntax or CaseSwitchLabelSyntax
            || (node.Parent is BinaryExpressionSyntax binary && binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression
                or SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression or SyntaxKind.GreaterThanExpression
                or SyntaxKind.GreaterThanOrEqualExpression or SyntaxKind.IsExpression);
    }

    private static ExpressionSyntax? TargetOf(InvocationExpressionSyntax call)
    {
        var arguments = call.ArgumentList.Arguments;
        return (arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "target")
            ?? (arguments.Count > 1 && arguments[1].NameColon is null ? arguments[1] : null))?.Expression;
    }

    /// <summary>The expression is a status the scan can read: an enum member, a number, an option value of one, or a conditional of those.</summary>
    private static bool StatesAStatus(ExpressionSyntax? expression) => expression switch
    {
        ParenthesizedExpressionSyntax inner => StatesAStatus(inner.Expression),
        CastExpressionSyntax cast => StatesAStatus(cast.Expression),
        BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var only] } => StatesAStatus(only.Expression),
        ConditionalExpressionSyntax either => StatesAStatus(either.WhenTrue) && StatesAStatus(either.WhenFalse),
        LiteralExpressionSyntax { Token.Value: int } => true,
        MemberAccessExpressionSyntax member => IsStatus(member, out _),
        _ => false,
    };

    private static bool NamesTheStatusColumn(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax { Token.Value: string text } => string.Equals(text, ImportBatchStore.StatusColumn, StringComparison.OrdinalIgnoreCase),
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == nameof(ImportBatchStore.StatusColumn),
        IdentifierNameSyntax { Parent: not MemberAccessExpressionSyntax } name => name.Identifier.ValueText == nameof(ImportBatchStore.StatusColumn),
        _ => false,
    };

    /// <summary>A property of an anonymous object that carries the column's name, written out (<c>new { sprk_batchstatus = x }</c>) or taken from the expression.</summary>
    private static bool NamesTheStatusColumn(AnonymousObjectMemberDeclaratorSyntax property) =>
        string.Equals(property.NameEquals?.Name.Identifier.ValueText ?? LastName(property.Expression), ImportBatchStore.StatusColumn, StringComparison.OrdinalIgnoreCase);

    /// <summary>A key and value pair of two arguments: <c>new KeyValuePair&lt;,&gt;(key, value)</c>, <c>KeyValuePair.Create(key, value)</c>, or
    /// <c>new(key, value)</c>, whose type the scan does not see, unless the second argument is text (a list of column names).</summary>
    private static bool IsPair(SyntaxNode? creation, ExpressionSyntax value) => creation switch
    {
        ObjectCreationExpressionSyntax { Type: var type } => LastName(type) == "KeyValuePair",
        ImplicitObjectCreationExpressionSyntax => value is not LiteralExpressionSyntax { Token.Value: string },
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } =>
            member.Name.Identifier.ValueText == "Create" && LastName(member.Expression) == "KeyValuePair",
        _ => false,
    };

    /// <summary>What a write gives the column: <c>[column] = value</c>, <c>{ column, value }</c>, <c>Method(column, value)</c> or a key and
    /// value pair; null for a read.</summary>
    private static ExpressionSyntax? ValueGivenTo(ExpressionSyntax column) => column.Parent switch
    {
        InitializerExpressionSyntax { Expressions: [var key, var value] } initializer
            when key == column && initializer.IsKind(SyntaxKind.ComplexElementInitializerExpression) => value,
        ArgumentSyntax { Parent: BracketedArgumentListSyntax { Parent: { Parent: AssignmentExpressionSyntax assignment } access } }
            when assignment.Left == access => assignment.Right,
        ArgumentSyntax { Parent: ArgumentListSyntax { Arguments: [var first, var second], Parent: InvocationExpressionSyntax call } } argument
            when argument == first && LastName(call.Expression) is "Add" or "TryAdd" or "SetAttributeValue" => second.Expression,
        ArgumentSyntax { Parent: ArgumentListSyntax { Arguments: { Count: 2 } pair, Parent: var creation } } argument
            when pair.First(a => a != argument).Expression is var value && IsPair(creation, value) => value,
        _ => null,
    };

    [Fact(DisplayName = "Task 049: the onboarding job moves no batch to Approved or Released")]
    public void TheJob_NeverApprovesOrReleases()
    {
        var jobRoot = Path.Combine(SourceScan.RepoRoot, "src", "server", "services", "Sprk.Onboarding.Job");
        Assert.True(Directory.Exists(jobRoot), "the job moved: re-point this test");
        var files = Directory.EnumerateFiles(jobRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(files);

        var problems = files.SelectMany(f => Findings(File.ReadAllText(f)).Select(p => $"{Path.GetRelativePath(SourceScan.RepoRoot, f)} {p}")).ToList();

        Assert.True(problems.Count == 0,
            "Only the BFF, for a person, moves an import batch to Approved or Released; the job states every other status it writes, and compares these two only (uac-r2 DEF-45):\n"
            + string.Join("\n", problems));
    }

    [Theory(DisplayName = "Task 049 guard control (must fire): a move to Approved or Released, by any spelling")]
    [InlineData("await store.TransitionAsync(batch, ImportBatchStatus.Approved, null, fields, ct);")]
    [InlineData("await store.TransitionAsync(batch, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released, ct: ct);")]
    [InlineData("await store.TransitionAsync(batch, ok ? ImportBatchStatus.Released : ImportBatchStatus.Failed, ct: ct);")]
    [InlineData("await store.TransitionAsync(target: next, batchId: id);")]
    [InlineData("await store.TransitionAsync(batch, next, ct: ct);")]
    [InlineData("await store.TransitionAsync(batch, Enum.Parse<ImportBatchStatus>(name), ct: ct);")]
    [InlineData("var next = ImportBatchStatus.Approved;")]
    [InlineData("ImportBatchStatus Next() => ImportBatchStatus.Released;")]
    [InlineData("row[\"sprk_batchstatus\"] = new OptionSetValue(100000003);")]
    [InlineData("row[\"sprk_batchstatus\"] = new OptionSetValue(100_000_007);")]
    [InlineData("row[ImportBatchStore.StatusColumn] = new OptionSetValue((int)next);")]
    [InlineData("row[ImportBatchStore.StatusColumn] = new OptionSetValue(100000000 + 3);")]
    [InlineData("var f = new Dictionary<string, object> { [StatusColumn] = value };")]
    [InlineData("var f = new Dictionary<string, object> { { \"sprk_batchstatus\", value } };")]
    [InlineData("fields.Add(ImportBatchStore.StatusColumn, value);")]
    [InlineData("var body = new { sprk_batchstatus = next };")]
    [InlineData("var body = new { sprk_name = name, Sprk_BatchStatus = (int)next };")]
    [InlineData("var body = new { sprk_batchstatus };")]
    [InlineData("var f = new KeyValuePair<string, object>(\"sprk_batchstatus\", next);")]
    [InlineData("var f = new System.Collections.Generic.KeyValuePair<string, object>(value: next, key: ImportBatchStore.StatusColumn);")]
    [InlineData("var f = KeyValuePair.Create(\"sprk_batchstatus\", next);")]
    [InlineData("KeyValuePair<string, object> f = new(\"sprk_batchstatus\", next);")]
    [InlineData("var body = \"{\\\"sprk_batchstatus\\\":100000007}\";")]
    [InlineData("var body = $\"{{\\\"{column}\\\":100000003}}\";")]
    public void Control_AMove_IsFound(string statement) => Assert.NotEmpty(Findings($"class C {{ async Task M() {{ {statement} }} }}"));

    [Theory(DisplayName = "Task 049 guard control (must fire): the enum imported by using static or an alias")]
    [InlineData("using static Spaarke.Dataverse.Onboarding.ImportBatchStatus;")]
    [InlineData("using S = Spaarke.Dataverse.Onboarding.ImportBatchStatus;")]
    public void Control_AnImport_IsFound(string directive) => Assert.NotEmpty(Findings(directive + " class C { }"));

    [Theory(DisplayName = "Task 049 guard control (must not fire): reading the two statuses, and moving to another")]
    [InlineData("if (batch.Status == ImportBatchStatus.Approved) return;")]
    [InlineData("if ((int)ImportBatchStatus.Released != value) return;")]
    [InlineData("if (batch.Status is ImportBatchStatus.Approved) return;")]
    [InlineData("if (batch.Status is not (ImportBatchStatus.Approved or ImportBatchStatus.Failed)) return;")]
    [InlineData("switch (batch.Status) { case ImportBatchStatus.Released: return; }")]
    [InlineData("var x = batch.Status switch { ImportBatchStatus.Approved => 1, _ => 2 };")]
    [InlineData("if (value == 100000003) return;")]
    [InlineData("await store.TransitionAsync(batch, ImportBatchStatus.Validated, null, fields, ct);")]
    [InlineData("await store.TransitionAsync(batch, passed ? ImportBatchStatus.Validated : ImportBatchStatus.Failed, ct: ct);")]
    [InlineData("await store.TransitionAsync(batchId: id, target: ImportBatchStatus.Loaded, ct: ct);")]
    [InlineData("row[ImportBatchStore.StatusColumn] = new OptionSetValue((int)ImportBatchStatus.Loading);")]
    [InlineData("var body = new { sprk_batchstatus = (int)ImportBatchStatus.Loaded };")]
    [InlineData("var body = new { sprk_name = next, status = batch.Status };")]
    [InlineData("var f = new KeyValuePair<string, object>(\"sprk_batchstatus\", new OptionSetValue((int)ImportBatchStatus.Failed));")]
    [InlineData("var f = new KeyValuePair<string, object>(\"sprk_failurecode\", code);")]
    [InlineData("var c = new ColumnSet(\"sprk_batchstatus\", name);")]
    [InlineData("ColumnSet c = new(\"sprk_batchstatus\", \"sprk_name\");")]
    [InlineData("var s = row[ImportBatchStore.StatusColumn];")]
    [InlineData("var s = row.GetAttributeValue<OptionSetValue>(\"sprk_batchstatus\");")]
    [InlineData("// moves to ImportBatchStatus.Approved, 100000003")]
    [InlineData("var x = OtherStatus.Approved;")]
    public void Control_ARead_IsNotFound(string statement) => Assert.Empty(Findings($"class C {{ async Task M() {{ {statement}\n }} }}"));
}
