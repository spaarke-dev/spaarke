using System.Text.Json.Nodes;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 Q-700-1 (owner 2026-12-10, uac-r2 condition 2): the memberless "Spaarke Product Content Owners" team in
/// the ROOT business unit owns Official rules release rows, and its role's ONE definition is
/// <c>config/product-content-owner-role.json</c>. The role must hold Read, at Basic, on <c>sprk_ruleset</c> and
/// <c>sprk_storedfile</c> ONLY — exactly <see cref="RecordOwnershipResolver.ProductContentTables"/>, under their metadata Read
/// privilege names — and no other privilege: any wider grant would let a holder of the role reach every release row. The team
/// name is the BFF's compiled fail-closed lookup key (<see cref="ProductContentOwnerTeam.DefaultOwnerTeamName"/>) and is never the
/// per-customer restricted-content team's (provisioning's H13 gate and the repair path match that name per customer unit).
/// <c>scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1</c> reads the file and keeps -Apply and -Verify apart.
/// Enforced by: this guard (the live file gives no finding; each seeded bad document gives its finding).
/// </summary>
public class ProductContentOwnerRoleGuardTests
{
    private const string FileName = "product-content-owner-role.json";
    private const string RoleName = "Product Content Owner";

    /// <summary>The ONE allowed privilege per table: its metadata Read privilege name (casing follows the schema name).</summary>
    private static readonly IReadOnlyDictionary<string, string> ReadPrivileges = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ruleset"] = "prvReadsprk_ruleset",
        ["sprk_storedfile"] = "prvReadsprk_StoredFile",
    };

    private static readonly string[] AllowedKeys =
        ["schemaVersion", "description", "howToExtend", "teamName", "roleName", "businessUnit", "access", "depth", "tables"];

    private static readonly string[] AllowedTableKeys = ["logicalName", "privilegeName", "reason", "evidence", "addedBy"];

    private static string LiveJson() => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", FileName));

    [Fact(DisplayName = "Q-700-1: the product content owner role is Read at Basic on sprk_ruleset and sprk_storedfile only, for the root team")]
    public void TheLiveFile_HasNoFinding() => Assert.Empty(Findings(LiveJson()));

    [Fact(DisplayName = "Q-700-1: the declared tables are exactly the resolver's Official release tables")]
    public void TheTables_AreTheResolversReleaseTables() =>
        Assert.Equal(RecordOwnershipResolver.ProductContentTables.Order(StringComparer.Ordinal), ReadPrivileges.Keys.Order(StringComparer.Ordinal));

    [Fact(DisplayName = "Q-700-1: the team is not the per-customer restricted-content team")]
    public void TheTeam_IsNotTheRestrictedContentTeam() =>
        Assert.NotEqual(RestrictedContentOwnerTeam.DefaultOwnerTeamName, ProductContentOwnerTeam.DefaultOwnerTeamName);

    [Fact(DisplayName = "Q-700-1: the script reads this file and keeps -Apply and -Verify apart")]
    public void TheScript_ReadsThisFile_AndKeepsApplyAndVerifySeparate()
    {
        var script = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "rules", "Deploy-RulesProductContentOwnerTeam.ps1"));
        Assert.Contains(FileName, script, StringComparison.Ordinal);
        Assert.Contains("if ($Apply -and $Verify) { throw", script, StringComparison.Ordinal);
        Assert.DoesNotContain(ProductContentOwnerTeam.DefaultOwnerTeamName, script, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Q-700-1 must fire: each seeded widening of the role gives a finding")]
    [InlineData("depth", "Deep")]
    [InlineData("access", "Write")]
    [InlineData("businessUnit", "customer")]
    [InlineData("teamName", "Spaarke Restricted Content Owners")]
    [InlineData("roleName", "Restricted Content Owner")]
    public void ASeededWidening_IsFound(string key, string value)
    {
        var file = JsonNode.Parse(LiveJson())!.AsObject();
        file[key] = value;
        Assert.NotEmpty(Findings(file.ToJsonString()));
    }

    [Fact(DisplayName = "Q-700-1 must fire: another table, a wrong privilege name, a missing table, a member list or another privilege is found")]
    public void SeededBadTables_AreFound()
    {
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray().Add(new JsonObject
        {
            ["logicalName"] = "sprk_policy",
            ["privilegeName"] = "prvReadsprk_Policy",
            ["reason"] = "seeded",
        }))));
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray()[0]!["privilegeName"] = "prvWritesprk_ruleset")));
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray().RemoveAt(1))));
        Assert.NotEmpty(Findings(Mutated(f => f["members"] = new JsonArray("someone"))));
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray()[0]!["depth"] = "Global")));
    }

    private static string Mutated(Action<JsonObject> change)
    {
        var file = JsonNode.Parse(LiveJson())!.AsObject();
        change(file);
        return file.ToJsonString();
    }

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Every way <paramref name="json"/> differs from the one allowed definition.</summary>
    internal static List<string> Findings(string json)
    {
        var findings = new List<string>();
        if (JsonNode.Parse(json) is not JsonObject file)
            return ["the file is not a JSON object"];

        foreach (var (key, _) in file)
            if (!AllowedKeys.Contains(key, StringComparer.Ordinal))
                findings.Add($"unexpected key '{key}' (no members, privileges or roles are declared here)");

        void Expect(string key, string expected)
        {
            if (!string.Equals(Text(file, key), expected, StringComparison.Ordinal))
                findings.Add($"'{key}' must be '{expected}', is '{Text(file, key)}'");
        }

        Expect("teamName", ProductContentOwnerTeam.DefaultOwnerTeamName);
        Expect("roleName", RoleName);
        Expect("businessUnit", "root");
        Expect("access", "Read");
        Expect("depth", "Basic");

        if (file["tables"] is not JsonArray tables)
            return [.. findings, "'tables' is missing"];

        var seen = new List<string>();
        foreach (var node in tables)
        {
            if (node is not JsonObject table)
            {
                findings.Add("a table entry is not an object");
                continue;
            }

            foreach (var (key, _) in table)
                if (!AllowedTableKeys.Contains(key, StringComparer.Ordinal))
                    findings.Add($"unexpected table key '{key}' (one Read privilege at the file's depth, nothing else)");

            var name = Text(table, "logicalName") ?? "";
            seen.Add(name);
            if (!ReadPrivileges.TryGetValue(name, out var privilege))
                findings.Add($"table '{name}' is not an Official release table");
            else if (!string.Equals(Text(table, "privilegeName"), privilege, StringComparison.Ordinal))
                findings.Add($"table '{name}' must hold exactly '{privilege}', holds '{Text(table, "privilegeName")}'");
            if (string.IsNullOrWhiteSpace(Text(table, "reason")))
                findings.Add($"table '{name}' has no reason");
        }

        if (seen.Count != seen.Distinct(StringComparer.Ordinal).Count())
            findings.Add("a table is listed twice");
        foreach (var missing in ReadPrivileges.Keys.Except(seen, StringComparer.Ordinal))
            findings.Add($"table '{missing}' is missing");

        return findings;
    }
}
