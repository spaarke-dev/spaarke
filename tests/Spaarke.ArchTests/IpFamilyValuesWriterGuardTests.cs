using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 035, DEF-31: a right's record of its family's values (<c>sprk_familyvalues</c>) is the application's, so the column
/// can be locked. No payload written as a person holds it, and no caller's body may name it.
/// <list type="number">
/// <item><b>Who names it.</b> The column is named in code, by its text or by <see cref="IpFamilyValues.Column"/>, only in <see cref="Allowed"/>:
/// a payload with the column cannot be built anywhere else.</item>
/// <item><b>How it is written.</b> Its writer (<see cref="IpFamilyValueWriter"/>) makes one kind of write: the application's, on a row version,
/// which takes no person to act as. Repair names it in two members only, and sends it in its own one write.</item>
/// <item><b>What a caller may send.</b> The registry refuses the column in every caller's update.</item>
/// <item><b>The retired column.</b> No code names <c>sprk_localfields</c>.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls that fire and controls that do not.
/// </summary>
/// <remarks><b>Limits.</b> A source scan: it does not see a name put together from parts, or a column passed through from data. The generic
/// paths that pass columns through ask the registry (3).</remarks>
public class IpFamilyValuesWriterGuardTests
{
    private const string Column = "sprk_familyvalues";
    private const string RetiredColumn = "sprk_localfields";
    private const string Writer = "Services/Ip/IpFamilyValueWriter.cs";
    private const string Rules = "Services/Ip/IpFamilyValues.cs";
    private const string Repair = "Services/RecordCreation/RecordCreationService.Repair.cs";

    /// <summary>The files that may name the column, and why.</summary>
    private static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Writer] = "The reader, and the writer after a create and a push.",
        [Rules] = "The rules of the record; it does no I/O.",
        [Repair] = "Repair reads the column with its row and sends the new text in its own one write.",
        ["Spaarke.Dataverse/FieldMapping/AccessModelSourceColumns.cs"] = "The list of columns that no mapping rule copies from a right.",
        ["Services/RecordCreation/RecordTableRules.Ip.cs"] = "The registry that refuses it in a caller's body and to a mapping rule.",
    };

    /// <summary>The members of Repair that name the column.</summary>
    private static readonly string[] RepairMembers = ["AddFamilyValues", "ColumnsEmptiedOnTheRight"];

    /// <summary>The write the writer may make: conditional on the row version, and as the application (it has no parameter for a person).</summary>
    private const string OneWrite = "UpdateIfRowVersionMatchesAsync";

    private static readonly Regex WriteCall = new(@"^(Update|Create|Upsert|Patch|Post|Put|Delete|Associate|Disassociate|Execute|Send)\w*$", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "IP family values: the column is named only by its writer, its rules, Repair and the registry")]
    public void TheColumnIsNamedOnlyWhereAllowed()
    {
        var naming = SourceScan.ServerSourceFiles()
            .Where(f => NamesTheColumn(SourceScan.ReadText(f)))
            .Select(f => f.Replace('\\', '/'))
            .ToList();

        var problems = naming.Where(f => !Allowed.Keys.Any(a => f.EndsWith("/" + a, StringComparison.Ordinal))).ToList();
        Assert.True(problems.Count == 0,
            "sprk_familyvalues is read and written by IpFamilyValueWriter and Repair only (as the application; never in a person's payload):\n  " + string.Join("\n  ", problems));

        var stale = Allowed.Keys.Where(a => !naming.Any(f => f.EndsWith("/" + a, StringComparison.Ordinal))).ToList();
        Assert.True(stale.Count == 0, "These no longer name the column; take them off the list: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP family values: the retired list of local fields is named by no code")]
    public void TheRetiredColumnIsNamedNowhere()
    {
        var naming = SourceScan.ServerSourceFiles().Where(f => NamesInText(SourceScan.ReadText(f), RetiredColumn)).Select(SourceScan.Relative).ToList();

        Assert.True(naming.Count == 0, "sprk_localfields is retired: nothing reads or writes it.\n  " + string.Join("\n  ", naming));
    }

    [Fact(DisplayName = "IP family values: the writer writes as the application, on a row version, and in no other way; the rules write nothing")]
    public void TheWriterMakesOneKindOfWrite()
    {
        Assert.Equal([OneWrite], WritesIn(SourceOf(Writer)).Distinct());
        Assert.Empty(WritesIn(SourceOf(Rules)));
        Assert.DoesNotContain(
            typeof(Spaarke.Dataverse.IGenericEntityService).GetMethods().Where(m => m.Name == OneWrite).SelectMany(m => m.GetParameters()),
            p => p.ParameterType == typeof(Guid?) || p.Name!.Contains("impersonate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact(DisplayName = "IP family values: Repair names the column only where it reads the entries and adds them to its patch")]
    public void RepairNamesTheColumnInTwoMembersOnly() => Assert.Equal(RepairMembers, MembersNaming(SourceOf(Repair)));

    [Fact(DisplayName = "IP family values: a caller's body that names the column is refused, and no mapping rule may write it")]
    public void ACallersBodyMayNotNameTheColumn()
    {
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", [Column]));
        Assert.Null(RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_name"]));
        Assert.Contains(Column, RecordTableRules.Find("sprk_ipright")!.MappingProtectedColumns);
        Assert.False(IpFieldOwnership.IsServerMark("sprk_ipright", Column, "1"));
    }

    [Theory(DisplayName = "IP family values (must fire): the column in a payload, by its text in any case, by the constant or inside a query")]
    [InlineData("""class C { object M() => new System.Collections.Generic.Dictionary<string, object> { ["sprk_familyvalues"] = "a" }; }""")]
    [InlineData("""class C { object M() => new { sprk_familyvalues = "a" }; }""")]
    [InlineData("""class C { void M(dynamic p) { p[IpFamilyValues.Column] = null; } }""")]
    [InlineData("""class C { void M(dynamic p) { p[Sprk.Bff.Api.Services.Ip.IpFamilyValues.Column] = null; } }""")]
    [InlineData("""using static Sprk.Bff.Api.Services.Ip.IpFamilyValues; class C { string A = Column; }""")]
    [InlineData("""using V = Sprk.Bff.Api.Services.Ip.IpFamilyValues; class C { string A = V.Column; }""")]
    [InlineData("""class C { string Q = "$select=sprk_name,SPRK_FamilyValues"; }""")]
    [InlineData("""class C { string Q(string x) => $"{{\"sprk_familyvalues\":\"{x}\"}}"; }""")]
    public void TheScanFires(string source) => Assert.True(NamesTheColumn(source));

    [Theory(DisplayName = "IP family values (must not fire): a comment, a documentation reference, another column, or another member of the rules")]
    [InlineData("""class C { /* sprk_familyvalues */ int A; } // sprk_familyvalues""")]
    [InlineData("""
                /// <summary><see cref="IpFamilyValues.Column"/> (sprk_familyvalues)</summary>
                class C { }
                """)]
    [InlineData("""class C { string Q = "sprk_familyvaluesnote,sprk_name"; }""")]
    [InlineData("""class C { object M(dynamic x) => IpFamilyValues.Parse(x.Column); }""")]
    public void TheScanDoesNotFire(string source) => Assert.False(NamesTheColumn(source));

    [Theory(DisplayName = "IP family values (must fire, must not fire): the retired column in code, and in a comment or another column's name")]
    [InlineData("""class C { object M() => new System.Collections.Generic.Dictionary<string, object> { ["sprk_localfields"] = "a" }; }""", true)]
    [InlineData("""class C { object M() => new { sprk_localfields = "a" }; }""", true)]
    [InlineData("""class C { string Q = "$select=sprk_name,SPRK_LocalFields"; }""", true)]
    [InlineData("""class C { string Q(string x) => $"{{\"sprk_localfields\":\"{x}\"}}"; }""", true)]
    [InlineData("""class C { /* sprk_localfields */ int A; } // sprk_localfields""", false)]
    [InlineData("""class C { string Q = "sprk_localfieldsnote"; }""", false)]
    public void TheRetiredColumnScan(string source, bool fires) => Assert.Equal(fires, NamesInText(source, RetiredColumn));

    [Fact(DisplayName = "IP family values: the member scan names each member that uses the column, and no other")]
    public void TheMemberScanNamesTheMembers() => Assert.Equal(["A", "B"], MembersNaming(
        """class C { void B(dynamic p) { p[IpFamilyValues.Column] = 1; } void A() { M("sprk_familyvalues"); } void D(dynamic x) { M(x.Column); } }"""));

    [Fact(DisplayName = "IP family values: the write scan sees another write in the writer, and not a read")]
    public void TheWriteScanSeesAnotherWrite()
    {
        Assert.Equal(["PatchAsync", "UpdateExistingRecordFieldsAsync"], WritesIn(
            "class C { async void M(dynamic u, dynamic a) { await u.PatchAsync(\"x\"); await a.UpdateExistingRecordFieldsAsync(1); await u.GetAsync(\"x\"); } }"));
        Assert.Empty(WritesIn("class C { async void M(dynamic a) { await a.RetrieveMultipleAsync(1); await patch(ct); } }"));
    }

    [Fact(DisplayName = "IP family values: the write scan sees a null-conditional write, and not a null-conditional read")]
    public void TheWriteScanSeesANullConditionalWrite()
    {
        Assert.Equal(["PatchAsync", "DeleteAsync"], WritesIn(
            "class C { async void M(dynamic u) { await u?.PatchAsync(\"x\"); await u?.Client.DeleteAsync(1); } }"));
        Assert.Empty(WritesIn("class C { async void M(dynamic u) { await u?.GetAsync(\"x\"); } }"));
    }

    private static string SourceOf(string file) =>
        SourceScan.ReadText(SourceScan.ServerSourceFiles().Single(f => f.Replace('\\', '/').EndsWith("/" + file, StringComparison.Ordinal)));

    /// <summary>Whether code (not a comment) names the column: in a text, as a name, or by the constant.</summary>
    private static bool NamesTheColumn(string source) =>
        NamesInText(source, Column)
        || (source.Contains(nameof(IpFamilyValues), StringComparison.Ordinal) && ConstantUses(CSharpSyntaxTree.ParseText(source).GetRoot()).Any());

    /// <summary>Whether code (not a comment) holds <paramref name="column"/> as an identifier, or as a whole word of a text.</summary>
    private static bool NamesInText(string source, string column) =>
        source.Contains(column, StringComparison.OrdinalIgnoreCase)
        && CSharpSyntaxTree.ParseText(source).GetRoot().DescendantTokens().Any(t => IsWord(t, column));

    private static bool IsWord(SyntaxToken token, string column) =>
        Regex.IsMatch(token.ValueText, $@"(?<![A-Za-z0-9_]){column}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The places that use <see cref="IpFamilyValues.Column"/>, also where a using gives the class another name or none.</summary>
    private static IEnumerable<SyntaxNode> ConstantUses(SyntaxNode root)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.NamespaceOrType.ToString().Split('.')[^1] == nameof(IpFamilyValues)).ToList();
        var names = usings.Where(u => u.Alias is not null).Select(u => u.Alias!.Name.Identifier.ValueText).Append(nameof(IpFamilyValues)).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. usings.Where(u => u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)),
            .. root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Where(m => m.Name.Identifier.ValueText == nameof(IpFamilyValues.Column) && names.Contains(m.Expression.ToString().Split('.')[^1])),
        ];
    }

    /// <summary>The members of a source that name the column.</summary>
    private static IReadOnlyList<string> MembersNaming(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        return root.DescendantTokens().Where(t => IsWord(t, Column)).Select(t => t.Parent!).Concat(ConstantUses(root))
            .Select(n => n.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText ?? "(outside a method)")
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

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
