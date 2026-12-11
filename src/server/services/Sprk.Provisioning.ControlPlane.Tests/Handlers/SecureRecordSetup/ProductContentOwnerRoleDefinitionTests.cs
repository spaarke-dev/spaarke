// -----------------------------------------------------------------------------
// ProductContentOwnerRoleDefinitionTests.cs
//
// H7b S31 (rules-engine-r1 Q-700-1; uac-r2 condition 8) — L2's reader of config/product-content-owner-role.json.
//   * The embedded bytes ARE the repository file (the csproj links it, never copies it), and they parse to the values the
//     BFF and the script use.
//   * Parse refuses what scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 Read-Config refuses (must-fire per rule;
//     the live file is the must-not-fire control).
//   * The BFF's owner-team-name setting: L2 does not set it anywhere (H4b's app settings come from the canonical manifest),
//     so the BFF uses its default, which ProductContentOwnerRoleGuardTests pins to the file's teamName. If L2 ever sets it,
//     this guard fails until the value is proved equal to the file's teamName. Must-fire controls run the same scanner over
//     seeded text.
// -----------------------------------------------------------------------------

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class ProductContentOwnerRoleDefinitionTests
{
    private static string RepoPath() => Path.Combine(RepoRoot(), "config", "product-content-owner-role.json");

    [Fact]
    public void TheEmbeddedBytes_AreTheRepositoryFile_ByteForByte()
    {
        ProductContentOwnerRoleDefinition.EmbeddedBytes().Should().Equal(File.ReadAllBytes(RepoPath()),
            "the csproj links the ONE file — never a copy");
    }

    [Fact]
    public void TheEmbeddedDefinition_ParsesToTheValuesTheBffAndTheScriptUse()
    {
        var embedded = ProductContentOwnerRoleDefinition.Embedded;

        embedded.TeamName.Should().Be("Spaarke Product Content Owners", "the BFF's default owner team name");
        embedded.RoleName.Should().Be("Product Content Owner");
        embedded.Tables.Should().Equal(
            new ProductContentOwnerTable("sprk_ruleset", "prvReadsprk_ruleset"),
            new ProductContentOwnerTable("sprk_storedfile", "prvReadsprk_StoredFile"));
        ProductContentOwnerRoleDefinition.Parse(File.ReadAllText(RepoPath())).SetHash().Should().Be(embedded.SetHash());
    }

    [Fact]
    public void TheSetHash_ChangesWithAPrivilegeName_SoAnEditedFileReRunsH7b()
    {
        var edited = Mutate(n => n["tables"]![1]!["privilegeName"] = "prvReadsprk_storedfile");

        ProductContentOwnerRoleDefinition.Parse(edited).SetHash().Should().NotBe(ProductContentOwnerRoleDefinition.Embedded.SetHash());
    }

    public static TheoryData<string, string> BadDocuments() => new()
    {
        { "schemaVersion", Mutate(n => n["schemaVersion"] = 2) },
        { "access", Mutate(n => n["access"] = "Write") },
        { "depth", Mutate(n => n["depth"] = "Global") },
        { "businessUnit", Mutate(n => n["businessUnit"] = "Acme Corporation") },
        { "members", Mutate(n => n["members"] = new JsonArray()) },
        { "membership", Mutate(n => n["membership"] = "none") },
        { "memberPrivilege", Mutate(n => n["memberPrivilege"] = "prvReadUser") },
        { "teamName", Mutate(n => n.Remove("teamName")) },
        { "roleName", Mutate(n => n["roleName"] = " ") },
        { "no tables", Mutate(n => n["tables"] = new JsonArray()) },
        { "an entry without privilegeName", Mutate(n => n["tables"]![0]!.AsObject().Remove("privilegeName")) },
        { "a table twice", Mutate(n => n["tables"]![1]!["logicalName"] = "SPRK_RULESET") },
        { "a privilege twice", Mutate(n => n["tables"]![1]!["privilegeName"] = "PRVREADSPRK_RULESET") },
        { "not JSON", "{ not json" },
    };

    [Theory]
    [MemberData(nameof(BadDocuments))]
    public void ABadDocument_IsRefused(string rule, string json)
    {
        FluentActions.Invoking(() => ProductContentOwnerRoleDefinition.Parse(json)).Should().Throw<InvalidOperationException>(rule)
            .WithMessage("config/product-content-owner-role.json is not a valid product content owner definition*");
    }

    // ------------------------------------------------------------ the BFF's owner-team-name setting (condition 8)

    // Built from parts so this file does not itself match.
    private static readonly string SectionName = "Product" + "Content";
    private static readonly Regex SettingKey = new(
        Regex.Escape(SectionName) + @"(:|__)OwnerTeamName", RegexOptions.CultureInvariant);

    [Fact]
    public void L2_DoesNotSetTheBffOwnerTeamNameSetting_SoTheBffDefaultWhichEqualsTheFileApplies()
    {
        var root = RepoRoot();
        var manifest = Path.Combine(root, "scripts", "canonical-secret-catalog", "manifest.yaml");
        File.Exists(manifest).Should().BeTrue("H4b's app settings come from the canonical manifest");
        var sources = new[] { "Api", "Core", "Sidecar", "Worker" }
            .Select(p => Path.Combine(root, "src", "server", "services", $"Sprk.Provisioning.ControlPlane.{p}"))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".bicep", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            .Append(manifest)
            .ToArray();
        sources.Length.Should().BeGreaterThan(100, "the scan reaches L2's sources");

        var hits = sources.Where(f => SetsTheSetting(File.ReadAllText(f))).Select(f => Path.GetRelativePath(root, f)).ToArray();

        hits.Should().BeEmpty(
            "L2 leaves the BFF's owner-team-name setting unset, so the BFF default (= the file's teamName) applies. To set it, " +
            "set it to ProductContentOwnerRoleDefinition.Embedded.TeamName and replace this guard with one proving the value equal");
    }

    [Theory]
    [InlineData("    - name: ProductContent__OwnerTeamName\n      value: Spaarke Product Content Owners")]
    [InlineData("settings[\"ProductContent:OwnerTeamName\"] = name;")]
    [InlineData("{ \"ProductContent\": { \"OwnerTeamName\": \"x\" } }")]
    public void TheSettingScanner_FiresOnSeededText(string text) => SetsTheSetting(text).Should().BeTrue();

    [Theory]
    [InlineData("ProductContentOwnerRoleDefinition.Embedded.TeamName")]
    [InlineData("// the product content owner team name")]
    [InlineData("\"OwnerTeamName\": \"x\"")]
    public void TheSettingScanner_DoesNotFireOnOtherText(string text) => SetsTheSetting(text).Should().BeFalse();

    private static bool SetsTheSetting(string text) =>
        SettingKey.IsMatch(text)
        || (text.Contains($"\"{SectionName}\"", StringComparison.Ordinal) && text.Contains("\"OwnerTeamName\"", StringComparison.Ordinal));

    // ------------------------------------------------------------ helpers

    private static string Mutate(Action<JsonObject> change)
    {
        var node = JsonNode.Parse(File.ReadAllText(RepoPath()))!.AsObject();
        change(node);
        return node.ToJsonString();
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("Repository root (Spaarke.sln) not found above the test output.");
    }
}
