using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 038: every table in a declared or embedded owner-role file has an <c>Entity.xml</c> in the
/// SpaarkeMaster solution source. Provisioning (H7b, H7c) and <c>scripts/Set-CustomerOwnerTeams.ps1</c> resolve each table's Read
/// privilege in the environment and stop when one is unknown, so a table that no SpaarkeMaster release can carry would stop the
/// setup of every declared team.
/// <para><b>The files</b>: every entry of the script's <c>$DeclaredRoleFiles</c> and <c>$DirectMessageRoleFiles</c>, and every
/// <c>config/*-owner-role.json</c> a project under <c>src/server</c> embeds.</para>
/// <para><b>Limit</b>: this checks the source. Which release an environment runs is the release process's to check
/// (<c>docs/procedures/SPAARKE-SOLUTION-RELEASE-PROCESS.md</c>).</para>
/// Enforced by: this guard (Stop hook and CI), with must-fire and must-not-fire controls.
/// <para><b>Maintenance.</b> Add the table's <c>Entity.xml</c> to SpaarkeMaster before, or together with, its entry in the file.</para>
/// </summary>
public class OwnerRoleTableSolutionSourceGuardTests
{
    private static readonly Regex ScriptArray = new(
        @"^\$(?:DeclaredRoleFiles|DirectMessageRoleFiles)\s*=\s*@\((?<body>[^)]*)\)", RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex XmlComment = new("<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex Embedded = new(
        @"<EmbeddedResource\s[^>]*?Include=""[^""]*[\\/]config[\\/](?<file>[^""\\/]+-owner-role\.json)""", RegexOptions.Compiled);

    private static string ConfigRoot => Path.Combine(SourceScan.RepoRoot, "config");

    private static string EntitiesRoot => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities");

    /// <summary>The files the script's two role-file arrays name (comments left out).</summary>
    internal static IReadOnlyList<string> ScriptFiles(string script) =>
        ScriptArray.Matches(script.ReplaceLineEndings("\n"))
            .SelectMany(m => m.Groups["body"].Value.Split('\n'))
            .SelectMany(line => Regex.Matches(line.Split('#')[0], "'([^']+)'").Select(m => m.Groups[1].Value))
            .ToArray();

    /// <summary>The owner-role files a project file embeds (comments left out).</summary>
    internal static IReadOnlyList<string> EmbeddedFiles(string project) =>
        Embedded.Matches(XmlComment.Replace(project, string.Empty)).Select(m => m.Groups["file"].Value).ToArray();

    /// <summary>Every declared or embedded owner-role file of the repository.</summary>
    private static IReadOnlyList<string> LiveFiles() =>
        ScriptFiles(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "Set-CustomerOwnerTeams.ps1")))
            .Concat(Directory.EnumerateFiles(Path.Combine(SourceScan.RepoRoot, "src", "server"), "*.csproj", SearchOption.AllDirectories)
                .SelectMany(p => EmbeddedFiles(File.ReadAllText(p))))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Every table of <paramref name="files"/> without an <c>Entity.xml</c> under <paramref name="entitiesRoot"/>, and every file
    /// that is absent or lists no table. The folder name is compared without case (a folder keeps the schema name's casing).
    /// </summary>
    internal static IReadOnlyList<string> Findings(string configRoot, string entitiesRoot, IEnumerable<string> files)
    {
        var shipped = Directory.EnumerateDirectories(entitiesRoot)
            .Where(d => File.Exists(Path.Combine(d, "Entity.xml")))
            .Select(d => Path.GetFileName(d)!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var findings = new List<string>();
        foreach (var file in files)
        {
            var path = Path.Combine(configRoot, file);
            if (!File.Exists(path))
            {
                findings.Add($"{file}: not in config/");
                continue;
            }
            var tables = JsonNode.Parse(File.ReadAllText(path))?["tables"] as JsonArray;
            if (tables is null || tables.Count == 0)
            {
                findings.Add($"{file}: lists no table");
                continue;
            }
            foreach (var entry in tables)
            {
                var table = (string?)entry?["logicalName"];
                if (string.IsNullOrWhiteSpace(table) || !shipped.Contains(table))
                    findings.Add($"{file}: {table} has no Entity.xml in SpaarkeMaster (src/dataverse/solutions/SpaarkeMaster/Entities)");
            }
        }
        return findings;
    }

    [Fact(DisplayName = "Task 038: every table in a declared or embedded owner-role file has an Entity.xml in SpaarkeMaster")]
    public void EveryOwnerRoleTable_IsInTheSolutionSource()
    {
        var findings = Findings(ConfigRoot, EntitiesRoot, LiveFiles());
        Assert.True(findings.Count == 0, "Add the table's Entity.xml to SpaarkeMaster first:\n" + string.Join("\n", findings));
    }

    [Fact(DisplayName = "Task 038 non-vacuity: the declared files, the Direct-message file and the embedded files are all found")]
    public void TheFiles_AreFound() =>
        Assert.Equal(
            new[]
            {
                "billing-rule-readers-role.json", "customer-configuration-owner-role.json", "direct-message-owner-role.json",
                "ip-owner-role.json", "product-content-owner-role.json", "restricted-content-owner-role.json", "secure-record-owner-role.json",
            },
            LiveFiles());

    [Fact(DisplayName = "Task 038 must fire: a table without an Entity.xml, an empty table list and an absent file are found; must not fire: a table that has one")]
    public void Findings_MustFireAndMustNotFire()
    {
        var root = Path.Combine(Path.GetTempPath(), "owner-role-tables-" + Guid.NewGuid().ToString("N"));
        try
        {
            var entities = Path.Combine(root, "Entities");
            Directory.CreateDirectory(Path.Combine(entities, "sprk_Shipped"));
            File.WriteAllText(Path.Combine(entities, "sprk_Shipped", "Entity.xml"), "<Entity />");
            Directory.CreateDirectory(Path.Combine(entities, "sprk_folderonly"));
            File.WriteAllText(Path.Combine(root, "good.json"), """{ "tables": [ { "logicalName": "sprk_shipped" } ] }""");
            File.WriteAllText(Path.Combine(root, "bad.json"),
                """{ "tables": [ { "logicalName": "sprk_shipped" }, { "logicalName": "sprk_folderonly" }, { "logicalName": "sprk_absent" } ] }""");
            File.WriteAllText(Path.Combine(root, "empty.json"), """{ "tables": [] }""");

            // Must not fire: the folder carries the schema name's casing.
            Assert.Empty(Findings(root, entities, ["good.json"]));

            // Must fire.
            var bad = Findings(root, entities, ["bad.json"]);
            Assert.Equal(2, bad.Count);
            Assert.Contains(bad, f => f.Contains("sprk_folderonly", StringComparison.Ordinal));
            Assert.Contains(bad, f => f.Contains("sprk_absent", StringComparison.Ordinal));
            Assert.Single(Findings(root, entities, ["empty.json"]));
            Assert.Single(Findings(root, entities, ["not-there.json"]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(DisplayName = "Task 038 must fire: a file added to either script array or embedded in a project is read; must not fire: a commented one, another config file")]
    public void TheSources_MustFireAndMustNotFire()
    {
        Assert.Equal(
            new[] { "a-role.json", "b-role.json", "d-role.json" },
            ScriptFiles("$DeclaredRoleFiles = @(\r\n    'a-role.json',\r\n    # 'x-role.json',\r\n    'b-role.json' # 'y-role.json'\r\n)\r\n$Other = @(\r\n    'z-role.json'\r\n)\r\n$DirectMessageRoleFiles = @(\r\n    'd-role.json'\r\n)\r\n"));
        Assert.Equal(
            new[] { "new-owner-role.json" },
            EmbeddedFiles("""
                <EmbeddedResource Include="..\..\config\new-owner-role.json" Link="x" />
                <!-- <EmbeddedResource Include="..\..\config\commented-owner-role.json" /> -->
                <EmbeddedResource Include="..\..\config\external-collaborator-role.json" />
                """));
    }
}
