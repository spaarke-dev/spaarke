using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 tasks 016 and 049 (uac-r2, 2026-12-25): an import batch counts as released or rolled back only when its
/// status and the person who made that move say so together. <see cref="ImportBatchStatuses.EndOf"/> is the one function that decides it;
/// no other server code decides anything on the two statuses.
/// </summary>
/// <remarks>
/// <para><b>Signal.</b> A scan of the syntax tree of every server source file that names the batch status. A finding is: Released or
/// RolledBack of <see cref="ImportBatchStatus"/>, by name or by option value (a number, or a string that holds it); an ordering comparison
/// with any status (it takes in the two without naming them); <see cref="ImportBatchEnd.None"/> excluded (<c>!=</c>, <c>is not</c>), which
/// takes in a batch whose person is missing; the signal contract's status lists; the enum imported by <c>using static</c> or an alias. Two
/// uses are allowed: the target of a <c>TransitionAsync</c> call (a move, not a reading) and the members in <see cref="Allowed"/>, each
/// with its reason. An allowed member that no longer names a status fails.</para>
/// <para><b>Known limits.</b> A reader that excludes other statuses (<c>!= Loading</c>) and so takes in the two is not seen, nor a
/// comparison of the status's text. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class ImportBatchEndGuardTests
{
    private const string Onboarding = "src/server/shared/Spaarke.Dataverse/Onboarding/";

    private static readonly string[] Ends = [nameof(ImportBatchStatus.Released), nameof(ImportBatchStatus.RolledBack)];
    private static readonly int[] EndValues = [(int)ImportBatchStatus.Released, (int)ImportBatchStatus.RolledBack];
    private static readonly string[] StatusLists = ["RequiredBatchStatus", "AcceptedBatchStatuses"];

    /// <summary>The members that name the two statuses, by file. None of them ends anything on a stored row by itself.</summary>
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        // The enum's own members and the one function.
        [Onboarding + "ImportBatchStatus.cs"] = ["ImportBatchStatus", nameof(ImportBatchStatuses.EndOf)],
        // Which moves exist.
        [Onboarding + "ImportBatchStateMachine.cs"] = ["UnconditionalMoves", "BaselineConditionedMove"],
        // The writer: which columns and which person a move carries.
        [Onboarding + "ImportBatchStore.cs"] = ["AllowedColumnsFor", nameof(ImportBatchStore.PersonColumnFor), "StoredPersonFor"],
        // The status each signal belongs to; whether a batch may be signalled is AcceptsBatch, which asks EndOf for the two.
        ["src/server/shared/Contracts/ImportBatchSignalContract.cs"] = ["RequiredBatchStatus", "AcceptedBatchStatuses", "AcceptsBatch"],
    };

    /// <summary>One finding: the member it stands in, and "line N: reason".</summary>
    internal sealed record Finding(string Member, string Text);

    /// <summary>The findings in one source file; none when the file does not name the batch status.</summary>
    internal static List<Finding> Findings(string source)
    {
        var findings = new List<Finding>();
        if (!source.Contains("ImportBatchSt", StringComparison.Ordinal)
            && !source.Contains("ImportBatchSnapshot", StringComparison.Ordinal)
            && !source.Contains(nameof(ImportBatchEnd), StringComparison.Ordinal)
            && !source.Contains("ImportBatchSignalContract", StringComparison.Ordinal)
            && !source.Contains(ImportBatchStore.StatusColumn, StringComparison.OrdinalIgnoreCase))
        {
            return findings;
        }

        void Add(SyntaxNode node, string reason) =>
            findings.Add(new Finding(MemberOf(node), $"line {node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {reason}"));

        foreach (var node in CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantNodes())
        {
            switch (node)
            {
                case MemberAccessExpressionSyntax member when StatusNamed(member) is { } name:
                    if (Ends.Contains(name) && !IsTransitionTarget(member))
                    {
                        Add(member, $"{name} read or listed");
                    }
                    else if (IsOrdered(member))
                    {
                        Add(member, $"an ordering comparison with {name}");
                    }

                    break;
                // A lone "x is ImportBatchStatus.Released" parses as a type test: the right side is a qualified name, no member access.
                case QualifiedNameSyntax { Left: var type, Right.Identifier.ValueText: var name } qualified
                    when LastName(type) == nameof(ImportBatchStatus) && Ends.Contains(name) && qualified.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null:
                    Add(qualified, $"{name} read or listed");
                    break;
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: nameof(ImportBatchEnd.None) } none
                    when LastName(none.Expression) == nameof(ImportBatchEnd) && IsExcluded(none):
                    Add(none, $"{nameof(ImportBatchEnd)}.{nameof(ImportBatchEnd.None)} excluded, which takes in {nameof(ImportBatchEnd.PersonMissing)}; name the ends meant instead");
                    break;
                case LiteralExpressionSyntax { Token.Value: int number } literal when EndValues.Contains(number):
                    Add(literal, $"the option value {number}");
                    break;
                case LiteralExpressionSyntax { Token.Value: string text } literal when HoldsEndValue(text):
                    Add(literal, "a string that holds the option value of Released or RolledBack");
                    break;
                case InterpolatedStringTextSyntax text when HoldsEndValue(text.TextToken.ValueText):
                    Add(text, "a string that holds the option value of Released or RolledBack");
                    break;
                case SimpleNameSyntax name when StatusLists.Contains(name.Identifier.ValueText):
                    Add(name, $"{name.Identifier.ValueText}, a list of statuses without their persons");
                    break;
                case UsingDirectiveSyntax { NamespaceOrType: { } type } directive
                    when (directive.StaticKeyword != default || directive.Alias is not null) && LastName(type) == nameof(ImportBatchStatus):
                    Add(directive, $"{nameof(ImportBatchStatus)} imported by using static or an alias");
                    break;
            }
        }

        return findings;
    }

    private static bool HoldsEndValue(string text) =>
        EndValues.Any(v => text.Contains(v.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));

    private static string? LastName(SyntaxNode node) => node switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => null,
    };

    private static string? StatusNamed(MemberAccessExpressionSyntax member) =>
        LastName(member.Expression) == nameof(ImportBatchStatus) ? member.Name.Identifier.ValueText : null;

    /// <summary>The type member (method, property, field) the node stands in; else its type.</summary>
    private static string MemberOf(SyntaxNode node)
    {
        foreach (var ancestor in node.AncestorsAndSelf())
        {
            switch (ancestor)
            {
                case MethodDeclarationSyntax method: return method.Identifier.ValueText;
                case PropertyDeclarationSyntax property: return property.Identifier.ValueText;
                case FieldDeclarationSyntax field: return field.Declaration.Variables[0].Identifier.ValueText;
                case BaseTypeDeclarationSyntax type: return type.Identifier.ValueText;
            }
        }

        return string.Empty;
    }

    private static SyntaxNode? Around(SyntaxNode node)
    {
        while (node.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
        {
            node = node.Parent;
        }

        return node.Parent;
    }

    private static bool IsOrdered(ExpressionSyntax status) =>
        Around(status) is RelationalPatternSyntax
        || (Around(status) is BinaryExpressionSyntax binary && binary.Kind() is SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
            or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression);

    /// <summary><c>!= value</c>, or <c>is not value</c> with no other value beside it.</summary>
    private static bool IsExcluded(ExpressionSyntax value)
    {
        var around = Around(value);
        if (around is not ConstantPatternSyntax pattern)
        {
            return around is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.NotEqualsExpression);
        }

        var outer = pattern.Parent;
        while (outer is ParenthesizedPatternSyntax)
        {
            outer = outer.Parent;
        }

        return outer is UnaryPatternSyntax;
    }

    /// <summary>The status is what a <c>TransitionAsync</c> call moves the batch to, directly or as an arm of a conditional.</summary>
    private static bool IsTransitionTarget(ExpressionSyntax status)
    {
        SyntaxNode node = status;
        while (node.Parent is ParenthesizedExpressionSyntax
               || (node.Parent is ConditionalExpressionSyntax either && either.Condition != node))
        {
            node = node.Parent;
        }

        return node.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } && LastName(call.Expression) == "TransitionAsync";
    }

    [Fact(DisplayName = "Tasks 016 and 049: only EndOf decides that an import batch is released or rolled back")]
    public void NoServerCode_ReadsTheTwoStatusesAlone()
    {
        var problems = new List<string>();
        var used = new HashSet<(string, string)>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var path = Path.GetRelativePath(SourceScan.RepoRoot, file).Replace('\\', '/');
            if (path.Split('/').Any(part => part.EndsWith(".Tests", StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var finding in Findings(SourceScan.ReadText(file)))
            {
                if (Allowed.TryGetValue(path, out var members) && members.Contains(finding.Member, StringComparer.Ordinal))
                {
                    used.Add((path, finding.Member));
                }
                else
                {
                    problems.Add($"{path} {finding.Member}, {finding.Text}");
                }
            }
        }

        problems.AddRange(Allowed.SelectMany(a => a.Value.Select(member => (a.Key, member))).Where(a => !used.Contains(a))
            .Select(a => $"{a.Key} {a.member}: names no end status any more; delete it from {nameof(Allowed)}"));

        Assert.True(problems.Count == 0,
            "A batch counts as released or rolled back only with the person who made the move: ask ImportBatchStatuses.EndOf with the status and "
            + "both persons from one read (uac-r2, 2026-12-25):\n" + string.Join("\n", problems));
    }

    [Theory(DisplayName = "Tasks 016 and 049 guard control (must fire): a consumer that decides on the status alone")]
    [InlineData("if (batch.Status == ImportBatchStatus.Released) Index(row);")]
    [InlineData("if (batch.Status is ImportBatchStatus.Released or ImportBatchStatus.RolledBack) Index(row);")]
    [InlineData("if (batch.Status is ImportBatchStatus.Released) Index(row);")]
    [InlineData("var lifted = batch.Status is ImportBatchStatus.RolledBack;")]
    [InlineData("var lifted = batch.Status is Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released && batch.ReleasedById is not null;")]
    [InlineData("if (facts.End != ImportBatchEnd.None) Index(row);")]
    [InlineData("if (ImportBatchStatuses.EndOf(status, releasedBy, rolledBackBy) is not ImportBatchEnd.None) Index(row);")]
    [InlineData("if (ImportBatchStatus.RolledBack != batch.Status) return;")]
    [InlineData("if (batch.Status == ImportBatchStatus.Released && batch.ReleasedById is not null) Index(row);")]
    [InlineData("switch (batch.Status) { case ImportBatchStatus.Released: Index(row); break; }")]
    [InlineData("var lifted = batch.Status switch { ImportBatchStatus.RolledBack => true, _ => false };")]
    [InlineData("var lifted = new[] { Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released }.Contains(status);")]
    [InlineData("var lifted = batch.Status > ImportBatchStatus.Verified;")]
    [InlineData("var lifted = batch.Status is >= ImportBatchStatus.Loaded;")]
    [InlineData("var lifted = row.GetAttributeValue<OptionSetValue>(\"sprk_batchstatus\").Value == 100000007;")]
    [InlineData("var lifted = row.GetAttributeValue<OptionSetValue>(ImportBatchStore.StatusColumn).Value is 100_000_009;")]
    [InlineData("var filter = \"sprk_batchstatus eq 100000007\";")]
    [InlineData("var filter = $\"{column} eq 100000009\"; // sprk_batchstatus")]
    [InlineData("var lifted = ImportBatchSignalContract.AcceptedBatchStatuses(type).Contains(status);")]
    [InlineData("await store.TransitionAsync(batch, status == ImportBatchStatus.Released ? next : other, ct: ct);")]
    public void Control_AReaderOfTheStatusAlone_IsFound(string statement)
    {
        var finding = Assert.Single(Findings($"class Consumer {{ async Task Run() {{ {statement}\n }} }}").DistinctBy(f => f.Member));
        Assert.Equal("Run", finding.Member);
    }

    [Theory(DisplayName = "Tasks 016 and 049 guard control (must fire): the enum imported by using static or an alias")]
    [InlineData("using static Spaarke.Dataverse.Onboarding.ImportBatchStatus;")]
    [InlineData("using S = Spaarke.Dataverse.Onboarding.ImportBatchStatus;")]
    public void Control_AnImport_IsFound(string directive) => Assert.NotEmpty(Findings(directive + " class C { }"));

    [Theory(DisplayName = "Tasks 016 and 049 guard control (must not fire): the shared function, a move, another status and another table's values")]
    [InlineData("if (ImportBatchStatuses.EndOf(status, releasedBy, rolledBackBy) is ImportBatchEnd.Released or ImportBatchEnd.RolledBack) Index(row);")]
    [InlineData("await store.TransitionAsync(batch, ImportBatchStatus.Released, null, counts, person, ct);")]
    [InlineData("await store.TransitionAsync(batch, undo ? ImportBatchStatus.RolledBack : ImportBatchStatus.Loaded, null, null, person, ct);")]
    [InlineData("if (batch.Status is ImportBatchStatus.Staged or ImportBatchStatus.Loading) return; // not ImportBatchStatus.Released, 100000007")]
    [InlineData("if (value == 100000007) return;")]
    [InlineData("if (request.Status == ReleaseStatus.Released) return;")]
    [InlineData("if (batch.Status is ImportBatchStatus.Loading) return;")]
    [InlineData("if (facts.End == ImportBatchEnd.None) return;")]
    [InlineData("if (facts.End is not (ImportBatchEnd.None or ImportBatchEnd.PersonMissing)) Index(row);")]
    public void Control_OtherCode_IsNotFound(string statement) =>
        Assert.Empty(Findings($"class Consumer {{ async Task Run() {{ {statement}\n }} }}"));

    [Fact(DisplayName = "Tasks 016 and 049 guard control (must not fire): a using alias of a type named like an end status")]
    public void Control_AUsingAlias_IsNotFound() => Assert.Empty(Findings("using Done = Contoso.ImportBatchStatus.Released; class C { }"));
}
