using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 035: a right's list of local fields (<c>sprk_localfields</c>) is the application's, so the column can be locked.
/// No payload written as a person holds it, and no caller's body may name it.
/// <list type="number">
/// <item><b>Who names it.</b> The column is named in code, by its text or by <see cref="IpFieldOwnership.LocalFieldsColumn"/>, only in
/// <see cref="Allowed"/>: a payload with the column cannot be built anywhere else.</item>
/// <item><b>How it is written.</b> Its writer (<see cref="IpLocalFieldMarks"/>) makes one kind of write: the application's, on a row version,
/// which takes no person to act as. It sends no request as the person but reads.</item>
/// <item><b>What a caller may send.</b> The registry refuses the column in every caller's update.</item>
/// <item><b>What the rules hand out.</b> The rules file (<see cref="IpFieldOwnership"/>) may name the column, but never as a key of a
/// dictionary or indexer, or inside a dictionary or object initializer: it hands out no payload that holds it.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls that fire and controls that do not.
/// </summary>
/// <remarks><b>Limits.</b> A source scan: it does not see a name put together from parts, or a column passed through from data. The generic
/// paths that pass columns through ask the registry (3).</remarks>
public class IpLocalFieldsWriterGuardTests
{
    private const string Column = "sprk_localfields";
    private const string Writer = "Services/Ip/IpLocalFieldMarks.cs";
    private const string Rules = "Services/Ip/IpFieldOwnership.cs";

    /// <summary>The files that may name the column, and why.</summary>
    private static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Writer] = "The one reader and writer.",
        [Rules] = "The rules of the list; it does no I/O and hands out no payload with the column.",
        ["Services/RecordCreation/RecordTableRules.Ip.cs"] = "The registry that refuses it in a caller's body and to a mapping rule.",
    };

    /// <summary>The write the writer may make: conditional on the row version, and as the application (it has no parameter for a person).</summary>
    private const string OneWrite = "UpdateRecordFieldsIfUnchangedAsync";

    private static readonly Regex WriteCall = new(@"^(Update|Create|Upsert|Patch|Post|Put|Delete|Associate|Disassociate|Execute|Send)\w*$", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "IP local fields: the column is named only by its writer, its rules and the registry")]
    public void TheColumnIsNamedOnlyWhereAllowed()
    {
        var naming = SourceScan.ServerSourceFiles()
            .Where(f => NamesTheColumn(SourceScan.ReadText(f)))
            .Select(f => f.Replace('\\', '/'))
            .ToList();

        var problems = naming.Where(f => !Allowed.Keys.Any(a => f.EndsWith("/" + a, StringComparison.Ordinal))).ToList();
        Assert.True(problems.Count == 0,
            "sprk_localfields is read and written by IpLocalFieldMarks only (as the application; never in a person's payload):\n  " + string.Join("\n  ", problems));

        var stale = Allowed.Keys.Where(a => !naming.Any(f => f.EndsWith("/" + a, StringComparison.Ordinal))).ToList();
        Assert.True(stale.Count == 0, "These no longer name the column; take them off the list: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP local fields: the rules of the list hand out no payload that holds the column")]
    public void TheRulesHandOutNoPayloadWithTheColumn()
    {
        var source = SourceScan.ReadText(SourceScan.ServerSourceFiles().Single(f => f.Replace('\\', '/').EndsWith("/" + Rules, StringComparison.Ordinal)));

        Assert.Empty(PayloadUsesOfTheColumn(source));
        Assert.Empty(IpFieldOwnership.LocalMarksFor(
            "sprk_ipright",
            [.. IpFieldOwnership.InventorLinkValueColumns, .. IpFieldOwnership.OwnershipValueColumns, "sprk_name", Column]));
    }

    [Theory(DisplayName = "IP local fields (must fire): the rules use the column as a key, or in a dictionary or object initializer")]
    [InlineData("""class C { object M() => new System.Collections.Generic.Dictionary<string, object> { [LocalFieldsColumn] = null }; }""")]
    [InlineData("""class C { object M() => new System.Collections.Generic.Dictionary<string, object> { { "sprk_localfields", null } }; }""")]
    [InlineData("""class C { void M(dynamic marks) { marks[IpFieldOwnership.LocalFieldsColumn] = null; } }""")]
    [InlineData("""class C { void M(dynamic marks) { marks.Add(LocalFieldsColumn, null); } }""")]
    [InlineData("""class C { object M() => new { sprk_localfields = "" }; }""")]
    public void ThePayloadScanFires(string source) => Assert.Single(PayloadUsesOfTheColumn(source));

    [Theory(DisplayName = "IP local fields (must not fire): the rules declare the column, compare with it, or key a payload by another")]
    [InlineData("""class C { const string LocalFieldsColumn = "sprk_localfields"; bool M(string name) => name != LocalFieldsColumn; }""")]
    [InlineData("""class C { void M(dynamic marks) { marks[InheritedFromFamilyColumn] = false; marks.Add("sprk_name", LocalFieldsLength); } }""")]
    public void ThePayloadScanDoesNotFire(string source) => Assert.Empty(PayloadUsesOfTheColumn(source));

    [Fact(DisplayName = "IP local fields: the writer writes as the application, on a row version, and in no other way")]
    public void TheWriterMakesOneKindOfWrite()
    {
        var source = SourceScan.ReadText(SourceScan.ServerSourceFiles().Single(f => f.Replace('\\', '/').EndsWith("/" + Writer, StringComparison.Ordinal)));

        Assert.Equal([OneWrite], WritesIn(source).Distinct());
        Assert.DoesNotContain(
            typeof(Spaarke.Dataverse.IFieldMappingDataverseService).GetMethods().Where(m => m.Name == OneWrite).SelectMany(m => m.GetParameters()),
            p => p.ParameterType == typeof(Guid?) || p.Name!.Contains("impersonate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact(DisplayName = "IP local fields: a caller's body that names the column is refused, and no mapping rule may write it")]
    public void ACallersBodyMayNotNameTheColumn()
    {
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", [Column]));
        Assert.Null(RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_name"]));
        Assert.False(IpFieldOwnership.IsServerMark("sprk_ipright", Column, "sprk_name"));
    }

    [Theory(DisplayName = "IP local fields (must fire): the column in a payload, by its text in any case, by the constant or inside a query")]
    [InlineData("""class C { object M() => new System.Collections.Generic.Dictionary<string, object> { ["sprk_localfields"] = "a" }; }""")]
    [InlineData("""class C { object M() => new { sprk_localfields = "a" }; }""")]
    [InlineData("""class C { void M(dynamic p) { p[IpFieldOwnership.LocalFieldsColumn] = null; } }""")]
    [InlineData("""class C { string Q = "$select=sprk_name,SPRK_LocalFields"; }""")]
    [InlineData("""class C { string Q(string x) => $"{{\"sprk_localfields\":\"{x}\"}}"; }""")]
    public void TheScanFires(string source) => Assert.True(NamesTheColumn(source));

    [Theory(DisplayName = "IP local fields (must not fire): a comment, a documentation reference, or another column")]
    [InlineData("""class C { /* sprk_localfields */ int A; } // sprk_localfields""")]
    [InlineData("""
                /// <summary><see cref="IpFieldOwnership.LocalFieldsColumn"/> (sprk_localfields)</summary>
                class C { }
                """)]
    [InlineData("""class C { string Q = "sprk_localfieldsnote,sprk_name"; }""")]
    public void TheScanDoesNotFire(string source) => Assert.False(NamesTheColumn(source));

    [Fact(DisplayName = "IP local fields: the write scan sees another write in the writer, and not a read")]
    public void TheWriteScanSeesAnotherWrite()
    {
        Assert.Equal(["PatchAsync", "UpdateExistingRecordFieldsAsync"], WritesIn(
            "class C { async void M(dynamic u, dynamic a) { await u.PatchAsync(\"x\"); await a.UpdateExistingRecordFieldsAsync(1); await u.GetAsync(\"x\"); } }"));
        Assert.Empty(WritesIn("class C { async void M(dynamic a) { await a.RetrieveRecordFieldsAsync(1); await patch(ct); } }"));
    }

    [Fact(DisplayName = "IP local fields: the write scan sees a null-conditional write, and not a null-conditional read")]
    public void TheWriteScanSeesANullConditionalWrite()
    {
        Assert.Equal(["PatchAsync", "DeleteAsync"], WritesIn(
            "class C { async void M(dynamic u) { await u?.PatchAsync(\"x\"); await u?.Client.DeleteAsync(1); } }"));
        Assert.Empty(WritesIn("class C { async void M(dynamic u) { await u?.GetAsync(\"x\"); } }"));
    }

    /// <summary>Whether code (not a comment) names the column: as an identifier, or as a whole word of a text.</summary>
    private static bool NamesTheColumn(string source)
    {
        if (!source.Contains(Column, StringComparison.OrdinalIgnoreCase) && !source.Contains(nameof(IpFieldOwnership.LocalFieldsColumn), StringComparison.Ordinal))
            return false;

        return CSharpSyntaxTree.ParseText(source).GetRoot().DescendantTokens().Any(IsTheColumn);
    }

    /// <summary>Whether a token names the column, by the constant or by its text.</summary>
    private static bool IsTheColumn(SyntaxToken token) =>
        token.ValueText == nameof(IpFieldOwnership.LocalFieldsColumn)
        || Regex.IsMatch(token.ValueText, $@"(?<![A-Za-z0-9_]){Column}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The places code uses the column as it would in a payload: a key, or inside a dictionary or object initializer.</summary>
    private static IReadOnlyList<string> PayloadUsesOfTheColumn(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantTokens()
            .Where(t => IsTheColumn(t) && t.Parent!.AncestorsAndSelf().Any(IsAPayloadPosition))
            .Select(t => t.Parent!.FirstAncestorOrSelf<StatementSyntax>()?.ToString() ?? t.Parent!.Parent!.ToString())
            .ToList();

    private static bool IsAPayloadPosition(SyntaxNode node) => node switch
    {
        BracketedArgumentListSyntax => true,
        AnonymousObjectCreationExpressionSyntax => true,
        InitializerExpressionSyntax initializer => initializer.Kind() is SyntaxKind.ObjectInitializerExpression
            or SyntaxKind.ComplexElementInitializerExpression or SyntaxKind.WithInitializerExpression,
        // The key argument of Add(key, value) and TryAdd(key, value).
        ArgumentSyntax { Parent: ArgumentListSyntax { Arguments.Count: > 1, Parent: InvocationExpressionSyntax call } list } argument =>
            list.Arguments[0] == argument && call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" or "TryAdd" },
        _ => false,
    };

    /// <summary>The names of the calls on another object that write, a null-conditional call included.</summary>
    private static IReadOnlyList<string> WritesIn(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(i => i.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax bound => bound.Name.Identifier.ValueText,
                _ => null,
            })
            .Where(n => n is not null && WriteCall.IsMatch(n)).Select(n => n!).ToList();
}
