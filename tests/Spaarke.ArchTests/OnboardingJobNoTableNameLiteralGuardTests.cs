using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 030 (spec FR-11, owner D-ON-02): the onboarding job (<c>src/server/services/Sprk.Onboarding.Job</c>)
/// names no Dataverse table in its code. Table names stand in <c>Registry/Descriptors/*.json</c>, so a new table is a new descriptor and
/// the pipeline has no branch on a table.
/// </summary>
/// <remarks>
/// <para><b>Signal.</b> A scan of the syntax tree of every job source file: a string literal, or a text part of an interpolated string,
/// that equals a table's logical name or a descriptor's entity set name, in any case. The tables are those with an <c>Entity.xml</c>
/// under <c>src/dataverse/solutions/</c> and those of the descriptors.</para>
/// <para><b>Known limits.</b> A name built from parts, and a constant of another assembly (the batch's own table is one), are not seen.
/// Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class OnboardingJobNoTableNameLiteralGuardTests
{
    private static readonly string JobFolder = Path.Combine(SourceScan.RepoRoot, "src", "server", "services", "Sprk.Onboarding.Job");

    private static readonly Lazy<HashSet<string>> TableNames = new(() =>
    {
        var solutions = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
        var names = Directory.EnumerateFiles(solutions, "Entity.xml", SearchOption.AllDirectories)
            .Select(file => Path.GetFileName(Path.GetDirectoryName(file)!).ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.UnionWith(DescriptorNames("table"));
        names.UnionWith(DescriptorNames("entitySet"));
        return names;
    });

    private static List<string> DescriptorNames(string member) =>
        [.. Directory.EnumerateFiles(Path.Combine(JobFolder, "Registry", "Descriptors"), "*.json").Select(file =>
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            return json.RootElement.GetProperty(member).GetString()!;
        })];

    /// <summary>The findings in one source file: each "file:line: the literal".</summary>
    internal static List<string> Findings(string file, string source, IReadOnlySet<string> tables) =>
        [.. CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot().DescendantTokens()
            .Where(token => token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.Utf8StringLiteralToken
                or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
                or SyntaxKind.Utf8SingleLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken
                or SyntaxKind.InterpolatedStringTextToken)
            .Where(token => tables.Contains(token.ValueText.Trim()))
            .Select(token => $"{file}:{token.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: \"{token.ValueText}\"")];

    [Fact(DisplayName = "Task 030: the onboarding job names no table in its code")]
    public void TheJob_NamesNoTable()
    {
        var findings = SourceScan.ServerSourceFiles()
            .Where(file => file.StartsWith(JobFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => Findings(SourceScan.Relative(file), SourceScan.ReadText(file), TableNames.Value)).ToList();

        Assert.True(findings.Count == 0,
            "The onboarding job names a table only in Registry/Descriptors/*.json (spec FR-11). Take the table from its descriptor:\n" + string.Join("\n", findings));
    }

    [Fact(DisplayName = "Task 030: the scan reads the job's sources, and knows the solution's tables and every descriptor's")]
    public void TheScan_ReadsSourcesAndTables()
    {
        Assert.Contains(SourceScan.ServerSourceFiles(), file => file == Path.Combine(JobFolder, "Registry", "TableDescriptorRegistry.cs"));
        Assert.Subset(TableNames.Value, new HashSet<string>(["contact", "sprk_matter", "sprk_importbatch", "sprk_mattertype_ref"]));
        Assert.NotEmpty(DescriptorNames("table"));
        Assert.All(DescriptorNames("table").Concat(DescriptorNames("entitySet")), name => Assert.Contains(name, TableNames.Value));
    }

    [Theory(DisplayName = "Task 030 guard control (must fire): a table name or an entity set name, by each spelling")]
    [InlineData("var t = \"sprk_matter\";")]
    [InlineData("var t = \"SPRK_Matter\";")]
    [InlineData("var t = @\"contact\";")]
    [InlineData("var t = \"sprk_matters\";")]
    [InlineData("var t = \"Contacts\";")]
    [InlineData("var t = \"\"\"sprk_matter\"\"\";")]
    [InlineData("var t = $\"sprk_matter\";")]
    [InlineData("var t = \"sprk_matter\"u8;")]
    [InlineData("if (table is \"sprk_matter\") { }")]
    [InlineData("var t = table switch { \"sprk_matter\" => 1, _ => 0 };")]
    public void Control_ATableName_IsFoundByFileAndLine(string line)
    {
        var finding = Assert.Single(Findings("Stage.cs", $"// one\nclass C {{ void M(string table) {{\n{line}\n}} }}", TableNames.Value));

        Assert.StartsWith("Stage.cs:3: ", finding);
    }

    [Theory(DisplayName = "Task 030 guard control (must not fire): a longer name, a sentence, a comment and an identifier")]
    [InlineData("var t = \"sprk_matternumber\";")]
    [InlineData("var t = \"The sprk_matter table\";")]
    [InlineData("var t = \"sprk_matters_list\";")]
    [InlineData("var t = \"The contacts of a batch\";")]
    [InlineData("var t = $\"{table}: sprk_matter is missing\";")]
    [InlineData("// \"sprk_matter\"")]
    [InlineData("var contact = 1;")]
    public void Control_AnotherText_IsNotFound(string line) =>
        Assert.Empty(Findings("Stage.cs", $"class C {{ void M(string table) {{\n{line}\n}} }}", TableNames.Value));
}
