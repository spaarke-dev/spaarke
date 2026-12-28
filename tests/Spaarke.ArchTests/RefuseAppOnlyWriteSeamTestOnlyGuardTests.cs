using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// uac-r2 pass 2 K4: the seam stays test-only. <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> has an optional fifth
/// parameter, <c>refuseWriterOnlyColumns</c>, that replaces the writer-only refusal (task 015 slice 4b commit 4). It exists so a
/// test can prove that a writer-only hit is refused whatever the replacement answers. A production call that passed it would
/// change which refusal words the writer-only arm, and a null answer from it is refused as undecided. No file under
/// <c>src/**</c> may pass it, by name or by position. The tests under <c>tests/**</c> may, and are not scanned.
/// </summary>
/// <remarks>
/// <para>A syntax walk, not a text search: an invocation whose called name is <c>RefuseAppOnlyWrite</c> (bare, or the last name
/// of a member access, qualified or not) is a violation when any argument is named <c>refuseWriterOnlyColumns</c>, or when it
/// has more than <see cref="ProductionParameterCount"/> arguments (the production signature without the seam is table, keys,
/// identity, logger, so a fifth argument of any form can only be the seam). The method's own declaration is a
/// <c>MethodDeclarationSyntax</c>, not an invocation, so it is never a use; comments, XML documentation and <c>cref</c>
/// attributes are trivia.</para>
/// <para>Known limit: the rule matches the method's name. A call through a method group or a delegate, or by reflection, is not
/// seen; the method is <c>internal</c>, and neither shape exists in the tree. Enforced by: this guard (ArchTests, CI and the
/// Stop hook). Must-fire: a named use and a positional use. Must-not-fire: a production call with and without a logger, the
/// declaration, a different method that has the same parameter name.</para>
/// </remarks>
public class RefuseAppOnlyWriteSeamTestOnlyGuardTests
{
    internal const string MethodName = "RefuseAppOnlyWrite";
    internal const string SeamParameter = "refuseWriterOnlyColumns";

    /// <summary>The parameters of <c>RefuseAppOnlyWrite</c> without the seam: table, keys, identity, logger.</summary>
    internal const int ProductionParameterCount = 4;

    /// <summary>One scan's answer: the offending uses, and how many calls of the method were seen.</summary>
    internal sealed record ScanResult(IReadOnlyList<string> Violations, int Calls);

    [Fact(DisplayName = "uac-r2 K4: no file under src/** passes RefuseAppOnlyWrite's refuseWriterOnlyColumns seam")]
    public void NoSourceFile_PassesTheSeam()
    {
        var violations = new List<string>();
        var calls = 0;
        foreach (var file in SrcSourceFiles())
        {
            var text = SourceScan.ReadText(file);
            if (!text.Contains(MethodName, StringComparison.Ordinal))
                continue;

            var result = Scan(SourceScan.Relative(file).Replace('\\', '/'), text);
            violations.AddRange(result.Violations);
            calls += result.Calls;
        }

        Assert.True(calls >= 5,
            $"Only {calls} calls of {MethodName} were found under src/**: the guard is vacuous or the method was renamed.");
        Assert.True(violations.Count == 0,
            $"{MethodName}'s {SeamParameter} parameter is a test seam (task 015 slice 4b commit 4; uac-r2 pass 2 K4): production "
            + $"code calls it with at most {ProductionParameterCount} arguments (table, keys, identity, logger) and never names "
            + "the seam. Offending calls:\n" + string.Join("\n", violations));
    }

    [Fact(DisplayName = "uac-r2 K4 control: a named use of the seam is flagged (must fire)")]
    public void ANamedUse_IsFlagged()
    {
        var result = Scan("src/Fake.cs", """
            class C
            {
                void M(System.Collections.Generic.IEnumerable<string> keys) =>
                    InheritedAccessPermission.RefuseAppOnlyWrite("sprk_event", keys, refuseWriterOnlyColumns: (_, _) => null);
            }
            """);

        Assert.Equal(1, result.Calls);
        Assert.Single(result.Violations);
        Assert.Contains("src/Fake.cs:4", result.Violations[0]);
    }

    [Fact(DisplayName = "uac-r2 K4 control: a named use after a logger, and a qualified call, are flagged (must fire)")]
    public void ANamedUseAfterALogger_IsFlagged()
    {
        var result = Scan("src/Fake.cs", """
            class C
            {
                void M(System.Collections.Generic.IEnumerable<string> keys, object logger) =>
                    Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite(
                        "sprk_event", keys, WriteIdentity.AppOnly, logger: logger, refuseWriterOnlyColumns: seam);
            }
            """);

        Assert.Equal(1, result.Calls);
        Assert.Single(result.Violations);
    }

    [Fact(DisplayName = "uac-r2 K4 control: a fifth positional argument is flagged (must fire)")]
    public void APositionalUse_IsFlagged()
    {
        var result = Scan("src/Fake.cs", """
            class C
            {
                void M(System.Collections.Generic.IEnumerable<string> keys, object logger, object seam)
                {
                    RefuseAppOnlyWrite("sprk_event", keys, WriteIdentity.AppOnly, logger, seam);
                }
            }
            """);

        Assert.Equal(1, result.Calls);
        Assert.Single(result.Violations);
        Assert.Contains("src/Fake.cs:5", result.Violations[0]);
    }

    [Fact(DisplayName = "uac-r2 K4 control: production calls with and without a logger, and the declaration, are not flagged (must not fire)")]
    public void ProductionCallsAndTheDeclaration_AreNotFlagged()
    {
        var result = Scan("src/Fake.cs", """
            class C
            {
                void M(System.Collections.Generic.IEnumerable<string> keys, string[] column, object logger)
                {
                    var a = InheritedAccessPermission.RefuseAppOnlyWrite("sprk_event", keys);
                    var b = InheritedAccessPermission.RefuseAppOnlyWrite("sprk_event", keys, WriteIdentity.Caller);
                    var c = InheritedAccessPermission.RefuseAppOnlyWrite("sprk_event", column, logger: logger);
                    var d = InheritedAccessPermission.RefuseAppOnlyWrite("sprk_event", keys, WriteIdentity.Caller, logger);
                    var e = InheritedAccessPermission.RefuseAppOnlyWrite(
                        table: "sprk_event", keys: keys, identity: WriteIdentity.AppOnly, logger: logger);
                }
            }

            static class InheritedAccessPermission
            {
                /// <param name="refuseWriterOnlyColumns">The seam, in a doc comment: <see cref="RefuseAppOnlyWrite"/>.</param>
                internal static object? RefuseAppOnlyWrite(
                    string? table, System.Collections.Generic.IEnumerable<string> keys, WriteIdentity identity = default, object? logger = null,
                    System.Func<string, System.Collections.Generic.IReadOnlyList<string>, object?>? refuseWriterOnlyColumns = null) => null;

                // RefuseAppOnlyWrite(t, k, i, l, refuseWriterOnlyColumns: s) in a comment is not a call
                static object? Other(System.Func<string, object?>? refuseWriterOnlyColumns = null) => Other(refuseWriterOnlyColumns: null);
            }
            """);

        Assert.Equal(5, result.Calls);
        Assert.Empty(result.Violations);
    }

    /// <summary>Every <c>.cs</c> file under <c>src/**</c>, excluding build output.</summary>
    private static IEnumerable<string> SrcSourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(SourceScan.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>The offending calls of <see cref="MethodName"/> in one file's text, and how many calls it has.</summary>
    internal static ScanResult Scan(string path, string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest));
        var violations = new List<string>();
        var calls = 0;
        foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = call.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                _ => null,
            };
            if (name != MethodName)
                continue;

            calls++;
            var arguments = call.ArgumentList.Arguments;
            var named = arguments.Any(a => a.NameColon?.Name.Identifier.ValueText == SeamParameter);
            if (named || arguments.Count > ProductionParameterCount)
            {
                var line = tree.GetLineSpan(call.Span).StartLinePosition.Line + 1;
                violations.Add($"{path}:{line}: {(named ? "names" : "passes a fifth argument to")} {SeamParameter}");
            }
        }

        return new ScanResult(violations, calls);
    }
}
