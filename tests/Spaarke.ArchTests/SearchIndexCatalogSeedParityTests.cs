using System.Text.RegularExpressions;
using Sprk.Bff.Api.Configuration;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #2429, owner decision 2026-10-29 (B) (field-mapping-server-write-path-r1 design §13.5 question 2): provisioning's H12b seeds the
/// <c>sprk_aisearchindex</c> catalog and sets <c>sprk_isdefault</c> on the row of the BFF's knowledge index. A stamp does not set
/// <c>AiSearch:KnowledgeIndexName</c>, so the BFF uses its own default (<see cref="AiSearchOptions.KnowledgeIndexName"/>); the control
/// plane has no reference to the BFF and names that index in one constant, <c>CanonicalIndexCatalog.KnowledgeIndexName</c>. This test
/// pins the two together: a rename on either side fails here, before a stamp marks the wrong row as the default.
/// </summary>
/// <remarks>
/// Read from source (comment-stripped), not from the L2 build output: the constant is a literal in one file.
/// MAINTENANCE: if the knowledge index is renamed, rename it in both places (and in scripts/ai-search's catalog, which
/// CanonicalIndexCatalog's header names); never point this test at a different constant.
/// </remarks>
public class SearchIndexCatalogSeedParityTests
{
    private static readonly Regex KnowledgeIndexConst = new(
        @"\bconst\s+string\s+KnowledgeIndexName\s*=\s*""(?<name>[^""]+)""\s*;", RegexOptions.Compiled);

    private static string CatalogPath => Path.Combine(
        SourceScan.RepoRoot, "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core", "Handlers", "AiSearchIndex", "CanonicalIndexCatalog.cs");

    [Fact]
    public void TheSeededDefaultIndex_IsTheBffsKnowledgeIndexDefault()
    {
        Assert.True(File.Exists(CatalogPath), $"CanonicalIndexCatalog.cs moved; re-point this test ({CatalogPath}).");
        var provisioning = KnowledgeIndexNameIn(SourceScan.CodeText(File.ReadAllLines(CatalogPath)));

        Assert.True(provisioning is not null, "CanonicalIndexCatalog.KnowledgeIndexName is not a string literal constant any more.");
        Assert.Equal(new AiSearchOptions().KnowledgeIndexName, provisioning);
    }

    [Fact]
    public void KnowledgeIndexNameIn_ReadsOnlyTheConstantsLiteral()
    {
        // Must fire: the constant's literal is read.
        Assert.Equal("spaarke-x-index", KnowledgeIndexNameIn("public const string KnowledgeIndexName = \"spaarke-x-index\";"));
        // Must not fire: another constant, a property, or no constant at all.
        Assert.Null(KnowledgeIndexNameIn("public const string FilesIndexName = \"spaarke-x-index\";"));
        Assert.Null(KnowledgeIndexNameIn("public string KnowledgeIndexName { get; } = \"spaarke-x-index\";"));
        Assert.Null(KnowledgeIndexNameIn("class C { }"));
    }

    private static string? KnowledgeIndexNameIn(string code)
        => KnowledgeIndexConst.Match(code) is { Success: true } match ? match.Groups["name"].Value : null;
}
