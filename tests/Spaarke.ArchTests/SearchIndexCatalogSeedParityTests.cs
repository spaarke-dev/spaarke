using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #3515 (owner decision 2026-10-29 (B)): provisioning's H12b seeds the Semantic Search index picker rows
/// (<c>DataverseWebApiSearchIndexCatalogSeeder.SeedRows</c>). The picker routes a row by the LABEL of its
/// <c>sprk_targetentitytype</c> (<c>src/client/code-pages/SemanticSearch/src/services/targetEntityNormalize.ts</c>): "Document" runs
/// a document search on the row's index, "Matter" / "Project" / "Invoice" a record search. A document search works only on the files
/// index, so a wrong option value or a wrong index breaks the picker on every stamp without any build failing. This test pins the seed
/// rows to their sources:
/// <list type="bullet">
/// <item>each seeded index name is a canonical, non-retired name of <c>CanonicalIndexCatalog</c> (the indexes H2b builds);</item>
/// <item>each seeded target type is an option of <c>sprk_aisearchindex_sprk_targetentitytype</c> in the solution's Entity.xml, and
/// the (index, label) pairs are exactly the five the routing needs (<see cref="ExpectedRows"/>);</item>
/// <item>exactly one seeded row is the default candidate, the files row.</item>
/// </list>
/// </summary>
/// <remarks>
/// Read from source (comment-stripped) and the solution XML, not from the L2 build output: the seed rows are literals in one file, and
/// this project has no reference to the control plane.
/// MAINTENANCE: a new picker row is a new line in SeedRows AND in <see cref="ExpectedRows"/>, with the routing reason in the seeder's
/// header; a renamed index changes CanonicalIndexCatalog (and scripts/ai-search's catalog) too. Never widen the row pattern to accept
/// a computed value: the literals are what this test can check.
/// </remarks>
public class SearchIndexCatalogSeedParityTests
{
    /// <summary>The picker rows the routing needs: (index, target entity type label, is the default candidate).</summary>
    private static readonly (string Index, string Label, bool Default)[] ExpectedRows =
    {
        ("spaarke-files-index", "Document", true),
        ("spaarke-records-index", "Matter", false),
        ("spaarke-records-index", "Project", false),
        ("spaarke-records-index", "Invoice", false),
        // ISS-071: the discovery index has the files index's schema (1024-token chunks), so a Document row searches it.
        ("spaarke-discovery-index", "Document", false),
    };

    private const string OptionSetName = "sprk_aisearchindex_sprk_targetentitytype";

    private static readonly Regex SeedRowsBlock = new(
        @"\bSeedRows\s*=\s*\[(?<rows>[^\]]*)\]\s*;", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex SeedRow = new(
        @"new\s*\(\s*""(?<index>[^""]+)""\s*,\s*""(?<display>[^""]+)""\s*,\s*(?<type>\d+)\s*,\s*(?<order>\d+)\s*,\s*IsDefaultCandidate:\s*(?<default>true|false)\s*\)",
        RegexOptions.Compiled);

    private static readonly Regex CanonicalBlock = new(
        @"\bCanonicalIndexNames\s*\{\s*get;\s*\}\s*=\s*ImmutableArray\.Create\((?<names>[^;]*)\)\s*;", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex RetiredBlock = new(
        @"\bRetiredIndexNames\s*\{\s*get;\s*\}\s*=\s*ImmutableHashSet\.Create\((?<names>[^;]*)\)\s*;", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex StringLiteral = new(@"""(?<value>[^""]*)""", RegexOptions.Compiled);

    private static string L2Path(params string[] parts) => Path.Combine(
        new[] { SourceScan.RepoRoot, "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core", "Handlers" }.Concat(parts).ToArray());

    private static string SeederPath => L2Path("AppConfigSeed", "DataverseWebApiSearchIndexCatalogSeeder.cs");

    private static string CatalogPath => L2Path("AiSearchIndex", "CanonicalIndexCatalog.cs");

    private static string EntityXmlPath => Path.Combine(
        SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_AISearchIndex", "Entity.xml");

    [Fact]
    public void TheSeededPickerRows_AreCanonicalIndexes_WithTheRoutingLabels_AndOneDefault()
    {
        foreach (var path in new[] { SeederPath, CatalogPath, EntityXmlPath })
            Assert.True(File.Exists(path), $"{path} moved; re-point this test.");

        var rows = SeedRowsIn(SourceScan.CodeText(File.ReadAllLines(SeederPath)));
        Assert.True(rows is { Count: > 0 }, "DataverseWebApiSearchIndexCatalogSeeder.SeedRows is not a list of literal rows any more.");
        var catalogCode = SourceScan.CodeText(File.ReadAllLines(CatalogPath));
        var canonical = NamesIn(CanonicalBlock, catalogCode);
        var retired = NamesIn(RetiredBlock, catalogCode);
        Assert.NotEmpty(canonical);
        Assert.NotEmpty(retired);
        var labels = OptionLabels(XDocument.Load(EntityXmlPath));
        Assert.NotEmpty(labels);

        var problems = ParityProblems(rows!, canonical, retired, labels).ToList();
        Assert.True(problems.Count == 0, "Search-index catalog seed rows out of parity (#3515):" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void ParityProblems_FiresOnEachDeviation_AndNotOnTheSanctionedRows()
    {
        var canonical = new List<string> { "spaarke-files-index", "spaarke-records-index", "spaarke-rag-references", "spaarke-discovery-index" };
        var retired = new List<string> { "spaarke-knowledge-index" };
        var labels = new Dictionary<int, string>
        {
            [100000000] = "All",
            [100000001] = "Matter",
            [100000002] = "Project",
            [100000003] = "Invoice",
            [100000004] = "Document",
        };
        const string sanctioned = """
            internal static readonly IReadOnlyList<CatalogSeedRow> SeedRows =
            [
                new("spaarke-files-index", "Files", 100000004, 10, IsDefaultCandidate: true),
                new("spaarke-records-index", "Matters", 100000001, 20, IsDefaultCandidate: false),
                new("spaarke-records-index", "Projects", 100000002, 30, IsDefaultCandidate: false),
                new("spaarke-records-index", "Invoices", 100000003, 40, IsDefaultCandidate: false),
                new("spaarke-discovery-index", "Discovery", 100000004, 50, IsDefaultCandidate: false),
            ];
            """;
        List<string> Problems(string code) => ParityProblems(SeedRowsIn(code) ?? new(), canonical, retired, labels).ToList();

        // Must not fire: the sanctioned rows.
        Assert.Empty(Problems(sanctioned));

        // Must fire, one change at a time: the files row seeded as All (the first version's defect); a record type on the files index;
        // a non-canonical index; a retired index; an option value Entity.xml lacks; no default; two defaults; a row dropped; a row added.
        Assert.NotEmpty(Problems(sanctioned.Replace("\"Files\", 100000004", "\"Files\", 100000000")));
        Assert.NotEmpty(Problems(sanctioned.Replace("new(\"spaarke-records-index\", \"Matters\"", "new(\"spaarke-files-index\", \"Matters\"")));
        Assert.NotEmpty(Problems(sanctioned.Replace("\"spaarke-records-index\", \"Invoices\"", "\"spaarke-invoices-index\", \"Invoices\"")));
        Assert.NotEmpty(Problems(sanctioned.Replace("\"spaarke-files-index\"", "\"spaarke-knowledge-index\"")));
        Assert.NotEmpty(Problems(sanctioned.Replace("100000003", "100000009")));
        Assert.NotEmpty(Problems(sanctioned.Replace("IsDefaultCandidate: true", "IsDefaultCandidate: false")));
        Assert.NotEmpty(Problems(sanctioned.Replace("30, IsDefaultCandidate: false", "30, IsDefaultCandidate: true")));
        var withoutProjects = Regex.Replace(sanctioned, @"[^\n]*""Projects""[^\n]*\n", string.Empty);
        Assert.Equal(4, SeedRowsIn(withoutProjects)!.Count);
        // ISS-071 must-fire: the discovery row seeded as a record type, or on a retired name (the knowledge-index-v2 row dev still holds).
        Assert.NotEmpty(Problems(sanctioned.Replace("\"Discovery\", 100000004", "\"Discovery\", 100000001")));
        Assert.NotEmpty(Problems(sanctioned.Replace("\"spaarke-discovery-index\"", "\"spaarke-knowledge-index\"")));
        Assert.NotEmpty(Problems(withoutProjects));
        Assert.NotEmpty(Problems(sanctioned.Replace("];", "    new(\"spaarke-rag-references\", \"Refs\", 100000000, 50, IsDefaultCandidate: false),\n];")));

        // The readers: a computed row is not a literal row (the list no longer parses), and the option labels come from the named set.
        Assert.Null(SeedRowsIn(sanctioned.Replace("100000004", "TargetEntityTypeDocument")));
        Assert.Null(SeedRowsIn("class C { }"));
        var xml = XDocument.Parse(
            "<root><optionset Name=\"other\"><options><option value=\"1\"><labels><label description=\"X\" languagecode=\"1033\" /></labels></option></options></optionset>"
            + $"<optionset Name=\"{OptionSetName}\"><options><option value=\"100000004\"><labels><label description=\"Document\" languagecode=\"1033\" /></labels></option></options></optionset></root>");
        Assert.Equal(new Dictionary<int, string> { [100000004] = "Document" }, OptionLabels(xml));
        Assert.Equal(new List<string> { "a", "b" }, NamesIn(CanonicalBlock, "CanonicalIndexNames { get; } = ImmutableArray.Create(\"a\", \"b\");"));
    }

    /// <summary>The seed rows' literals, or null when the list is missing or holds an entry that is not a literal row.</summary>
    private static List<(string Index, string Display, int Type, int Order, bool Default)>? SeedRowsIn(string code)
    {
        if (SeedRowsBlock.Match(code) is not { Success: true } block)
            return null;

        var body = block.Groups["rows"].Value;
        var rows = SeedRow.Matches(body).Select(m => (m.Groups["index"].Value, m.Groups["display"].Value,
            int.Parse(m.Groups["type"].Value, System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(m.Groups["order"].Value, System.Globalization.CultureInfo.InvariantCulture), m.Groups["default"].Value == "true")).ToList();
        var entries = Regex.Matches(body, @"\bnew\s*\(").Count;
        return rows.Count == 0 || rows.Count != entries ? null : rows;
    }

    private static List<string> NamesIn(Regex block, string code)
        => block.Match(code) is { Success: true } m
            ? StringLiteral.Matches(m.Groups["names"].Value).Select(s => s.Groups["value"].Value).ToList()
            : new List<string>();

    /// <summary>The option values of <see cref="OptionSetName"/> and their 1033 labels.</summary>
    private static Dictionary<int, string> OptionLabels(XDocument xml)
        => xml.Descendants("optionset")
            .Where(o => (string?)o.Attribute("Name") == OptionSetName)
            .SelectMany(o => o.Descendants("option"))
            .ToDictionary(
                o => int.Parse((string)o.Attribute("value")!, System.Globalization.CultureInfo.InvariantCulture),
                o => (string?)o.Descendants("label").FirstOrDefault(l => (string?)l.Attribute("languagecode") == "1033")?.Attribute("description") ?? string.Empty);

    private static IEnumerable<string> ParityProblems(
        IReadOnlyList<(string Index, string Display, int Type, int Order, bool Default)> rows,
        IReadOnlyCollection<string> canonical, IReadOnlyCollection<string> retired, IReadOnlyDictionary<int, string> labels)
    {
        foreach (var row in rows)
        {
            if (!canonical.Contains(row.Index, StringComparer.Ordinal))
                yield return $"'{row.Index}' ({row.Display}) is not a canonical index of CanonicalIndexCatalog";
            if (retired.Contains(row.Index, StringComparer.OrdinalIgnoreCase))
                yield return $"'{row.Index}' ({row.Display}) is a retired index";
            if (!labels.ContainsKey(row.Type))
                yield return $"'{row.Index}' ({row.Display}): target entity type {row.Type} is not an option of {OptionSetName} in Entity.xml";
        }

        var seeded = rows.Select(r => (r.Index, Label: labels.TryGetValue(r.Type, out var label) ? label : $"({r.Type})", r.Default))
            .OrderBy(r => r.Index, StringComparer.Ordinal).ThenBy(r => r.Label, StringComparer.Ordinal).ToList();
        var expected = ExpectedRows.OrderBy(r => r.Index, StringComparer.Ordinal).ThenBy(r => r.Label, StringComparer.Ordinal).ToList();
        if (!seeded.SequenceEqual(expected))
            yield return $"seeded (index, label, default) rows [{string.Join("; ", seeded)}] are not the routing's [{string.Join("; ", expected)}]";

        if (rows.Count(r => r.Default) != 1)
            yield return $"{rows.Count(r => r.Default)} seeded rows are the default candidate (exactly one expected)";
    }
}
