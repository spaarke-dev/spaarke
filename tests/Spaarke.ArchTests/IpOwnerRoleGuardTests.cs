using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 038 (uac-r2 ruling 2026-12-11; design notes/task-038-design.md §3, §7): the memberless
/// "Spaarke IP Record Owners" team owns every non-secure IP row, and its role's ONE definition is <c>config/ip-owner-role.json</c>.
/// The role holds Read, at Basic, on exactly the IP owner tables (<see cref="RecordOwnershipResolver.IpOwnerTables"/>) under their
/// metadata Read privilege names, and nothing else: no depth, access type, member or other privilege, because people read IP rows
/// through IP User (held through "Spaarke IP Users"), never through this role.
/// <para><b>The table source (design F3-5)</b> is the union of three lists, and <see cref="RecordOwnershipResolver.IpOwnerTables"/>
/// and the file's tables must both equal it:</para>
/// <list type="bullet">
/// <item>the SpaarkeMaster <c>Entities/sprk_ip*/Entity.xml</c> whose ownership is <c>UserOwned</c> (the <c>*_ref</c> tables are
/// organisation-owned and are left out);</item>
/// <item>the IP tables in <see cref="SecureChildLineage"/> (its children and <see cref="SecureChildLineage.NonGrantRoots"/>);</item>
/// <item><see cref="PendingTables"/>: IP tables whose <c>Entity.xml</c> has not shipped yet. A pending table whose
/// <c>Entity.xml</c> exists fails <see cref="ThePendingList_OnlyShrinks"/>, so the list only shrinks.</item>
/// </list>
/// Enforced by: this guard (Stop hook and CI), with must-fire controls for each widening and for each list.
/// <para><b>Maintenance.</b> A new user-owned IP table: add it to <c>RecordOwnershipResolver.IpOwnerTableSet</c> and to
/// <c>config/ip-owner-role.json</c> (an owner ruling, uac-r2), with its metadata Read privilege name in <see cref="ReadPrivileges"/>;
/// until its <c>Entity.xml</c> ships in SpaarkeMaster, also to <see cref="PendingTables"/>. When the <c>Entity.xml</c> lands,
/// remove it from <see cref="PendingTables"/> in the same change (the guard fails until you do). Never widen the depth or access.</para>
/// </summary>
public class IpOwnerRoleGuardTests
{
    private const string FileName = "ip-owner-role.json";
    private const string RoleName = "IP Record Owner";

    /// <summary>IP tables whose SpaarkeMaster <c>Entity.xml</c> has not shipped. Empty since the merge of origin/master (2026-12-17):
    /// SpaarkeMaster 1.4.0.0 (#4227, #4378) ships task 060's renewal and task 037's run table.</summary>
    internal static readonly string[] PendingTables = [];

    /// <summary>The ONE allowed privilege per table: its metadata Read privilege name (the IP schema names are lower case).</summary>
    private static readonly IReadOnlyDictionary<string, string> ReadPrivileges = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ipfamily"] = "prvReadsprk_ipfamily",
        ["sprk_ipright"] = "prvReadsprk_ipright",
        ["sprk_iprightlink"] = "prvReadsprk_iprightlink",
        ["sprk_ipinventor"] = "prvReadsprk_ipinventor",
        ["sprk_ipinventorlink"] = "prvReadsprk_ipinventorlink",
        ["sprk_ipownership"] = "prvReadsprk_ipownership",
        ["sprk_iptrademarkclass"] = "prvReadsprk_iptrademarkclass",
        ["sprk_ipdesignitem"] = "prvReadsprk_ipdesignitem",
        ["sprk_iprenewal"] = "prvReadsprk_iprenewal",
        ["sprk_ipwizardrun"] = "prvReadsprk_ipwizardrun",
    };

    private static readonly string[] AllowedKeys =
        ["schemaVersion", "description", "howToExtend", "teamName", "roleName", "businessUnit", "access", "depth", "tables"];

    private static readonly string[] AllowedTableKeys = ["logicalName", "privilegeName", "reason", "evidence", "addedBy"];

    private static readonly Regex UserOwned = new(@"<OwnershipTypeMask>\s*UserOwned\s*</OwnershipTypeMask>", RegexOptions.Compiled);

    private static string EntitiesRoot => Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities");

    private static string LiveJson() => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", FileName));

    /// <summary>The SpaarkeMaster <c>sprk_ip*</c> entities whose ownership is UserOwned.</summary>
    internal static IReadOnlyList<string> UserOwnedIpEntities(string entitiesRoot) =>
        Directory.EnumerateDirectories(entitiesRoot, "sprk_ip*")
            .Where(d => File.Exists(Path.Combine(d, "Entity.xml")) && UserOwned.IsMatch(File.ReadAllText(Path.Combine(d, "Entity.xml"))))
            .Select(d => Path.GetFileName(d).ToLowerInvariant())
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The IP tables <see cref="SecureChildLineage"/> knows: its children and the non-grant roots (the family).</summary>
    internal static IReadOnlyList<string> LineageIpTables() =>
        SecureChildLineage.Children.Keys.Concat(SecureChildLineage.NonGrantRoots)
            .Where(t => t.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The design's source: SpaarkeMaster UserOwned ∪ lineage IP tables ∪ pending.</summary>
    internal static IReadOnlyList<string> SourceUnion(IEnumerable<string> userOwned, IEnumerable<string> lineage, IEnumerable<string> pending) =>
        userOwned.Concat(lineage).Concat(pending).Select(t => t.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static IReadOnlyList<string> LiveUnion() => SourceUnion(UserOwnedIpEntities(EntitiesRoot), LineageIpTables(), PendingTables);

    [Fact(DisplayName = "Task 038: the IP owner role is Read at Basic on exactly the IP owner tables, for the memberless IP owner team")]
    public void TheLiveFile_HasNoFinding() => Assert.Empty(Findings(LiveJson()));

    [Fact(DisplayName = "Task 038: the resolver's IP owner tables equal SpaarkeMaster UserOwned ∪ lineage IP tables ∪ pending")]
    public void TheResolversTables_AreTheSourceUnion()
    {
        var union = LiveUnion();
        Assert.Equal(10, union.Count); // non-vacuity: the ten tables of design §1
        Assert.Equal(union, RecordOwnershipResolver.IpOwnerTables.Select(t => t.ToLowerInvariant()).Order(StringComparer.Ordinal));
        Assert.Equal(union, ReadPrivileges.Keys.Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "Task 038: the file's tables equal the source union")]
    public void TheFilesTables_AreTheSourceUnion()
    {
        var tables = JsonNode.Parse(LiveJson())!["tables"]!.AsArray()
            .Select(t => Text(t!.AsObject(), "logicalName")!.ToLowerInvariant()).Order(StringComparer.Ordinal);
        Assert.Equal(LiveUnion(), tables);
    }

    [Fact(DisplayName = "Task 038: a pending table whose Entity.xml exists fails, so the pending list only shrinks")]
    public void ThePendingList_OnlyShrinks()
    {
        var shipped = ShippedPending(EntitiesRoot, PendingTables);
        Assert.True(shipped.Count == 0,
            "Remove from IpOwnerRoleGuardTests.PendingTables (its Entity.xml has shipped, so the SpaarkeMaster source now names it): "
            + string.Join(", ", shipped));
    }

    /// <summary>The <paramref name="pending"/> tables whose <c>Entity.xml</c> exists under <paramref name="entitiesRoot"/>.</summary>
    internal static IReadOnlyList<string> ShippedPending(string entitiesRoot, IEnumerable<string> pending) =>
        pending.Where(t => File.Exists(Path.Combine(entitiesRoot, t, "Entity.xml"))).ToArray();

    [Fact(DisplayName = "Task 038 must fire: a shipped pending table is reported, a new UserOwned IP entity changes the union; the pending tables are pending")]
    public void TheSourceChecks_MustFire()
    {
        var root = Path.Combine(Path.GetTempPath(), "ip038-guard-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sprk_ipnewtable"));
            File.WriteAllText(Path.Combine(root, "sprk_ipnewtable", "Entity.xml"), "<Entity><OwnershipTypeMask>UserOwned</OwnershipTypeMask></Entity>");
            Directory.CreateDirectory(Path.Combine(root, "sprk_ipthing_ref"));
            File.WriteAllText(Path.Combine(root, "sprk_ipthing_ref", "Entity.xml"), "<Entity><OwnershipTypeMask>OrgOwned</OwnershipTypeMask></Entity>");

            // Must fire: a new UserOwned IP entity is in the union, so the resolver's set no longer equals it.
            var seeded = SourceUnion(UserOwnedIpEntities(root), LineageIpTables(), PendingTables);
            Assert.Contains("sprk_ipnewtable", seeded);
            Assert.NotEqual(seeded, RecordOwnershipResolver.IpOwnerTables.Select(t => t.ToLowerInvariant()).Order(StringComparer.Ordinal));
            // Must not fire: an organisation-owned *_ref table is never in it.
            Assert.DoesNotContain("sprk_ipthing_ref", seeded);

            // Must fire: a pending table whose Entity.xml has shipped is reported, so the pending list only shrinks.
            // A fixture pending list (the live one is empty): not reported until its Entity.xml exists, then reported.
            string[] fixturePending = ["sprk_ipwizardrun"];
            Assert.Empty(ShippedPending(root, fixturePending));
            Directory.CreateDirectory(Path.Combine(root, "sprk_ipwizardrun"));
            File.WriteAllText(Path.Combine(root, "sprk_ipwizardrun", "Entity.xml"), "<Entity><OwnershipTypeMask>UserOwned</OwnershipTypeMask></Entity>");
            Assert.Equal(new[] { "sprk_ipwizardrun" }, ShippedPending(root, fixturePending));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        // The formerly pending tables have shipped (SpaarkeMaster 1.4.0.0, merged from origin/master 2026-12-17): the list is empty
        // and both are SpaarkeMaster UserOwned entities, so the union holds them without it.
        Assert.Empty(PendingTables);
        Assert.Contains("sprk_iprenewal", UserOwnedIpEntities(EntitiesRoot));
        Assert.Contains("sprk_ipwizardrun", UserOwnedIpEntities(EntitiesRoot));
    }

    [Fact(DisplayName = "Task 038: the IP owner tables are disjoint from the restricted-content and product-content sets")]
    public void TheIpSet_IsDisjointFromTheOtherOwnerSets()
    {
        Assert.Empty(RecordOwnershipResolver.IpOwnerTables.Intersect(RecordOwnershipResolver.RestrictedContentTables, StringComparer.OrdinalIgnoreCase));
        Assert.Empty(RecordOwnershipResolver.IpOwnerTables.Intersect(RecordOwnershipResolver.ProductContentTables, StringComparer.OrdinalIgnoreCase));
    }

    [Fact(DisplayName = "Task 038: the team is not the members' team, the restricted-content team or the Secure Record Owners team")]
    public void TheTeam_IsItsOwn()
    {
        Assert.NotEqual(IpRecordOwnerTeam.DefaultMembersTeamName, IpRecordOwnerTeam.DefaultOwnerTeamName, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(RestrictedContentOwnerTeam.DefaultOwnerTeamName, IpRecordOwnerTeam.DefaultOwnerTeamName, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(SecureRecordOwnerTeam.DefaultOwnerTeamName, IpRecordOwnerTeam.DefaultOwnerTeamName, StringComparer.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "Task 038: every IP table in the lineage is in secure-record-owner-role.json, sprk_ipinventor excepted (Q2)")]
    public void EveryLineageIpTable_IsInTheSecureRecordOwnerRole()
    {
        var secure = JsonNode.Parse(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", "secure-record-owner-role.json")))!["tables"]!
            .AsArray().Select(t => Text(t!.AsObject(), "logicalName")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = LineageIpTables().Where(t => t != "sprk_ipinventor" && !secure.Contains(t)).ToArray();
        Assert.True(missing.Length == 0, "An IP lineage table is missing from config/secure-record-owner-role.json: " + string.Join(", ", missing));
        Assert.DoesNotContain("sprk_ipinventor", LineageIpTables()); // Q2: never secure, so never a lineage table
    }

    [Theory(DisplayName = "Task 038 must fire: each seeded widening of the role gives a finding")]
    [InlineData("depth", "Deep")]
    [InlineData("depth", "Global")]
    [InlineData("access", "Write")]
    [InlineData("businessUnit", "root")]
    [InlineData("teamName", "Spaarke IP Users")]
    [InlineData("roleName", "IP User")]
    public void ASeededWidening_IsFound(string key, string value)
    {
        var file = JsonNode.Parse(LiveJson())!.AsObject();
        file[key] = value;
        Assert.NotEmpty(Findings(file.ToJsonString()));
    }

    [Fact(DisplayName = "Task 038 must fire: another table, a wrong privilege name, a missing table, a member list or another privilege is found")]
    public void SeededBadTables_AreFound()
    {
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray().Add(new JsonObject
        {
            ["logicalName"] = "sprk_policy",
            ["privilegeName"] = "prvReadsprk_Policy",
            ["reason"] = "seeded",
        }))));
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray()[0]!["privilegeName"] = "prvWritesprk_ipfamily")));
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray()[0]!["privilegeName"] = "prvReadsprk_IpFamily")));
        Assert.NotEmpty(Findings(Mutated(f => f["tables"]!.AsArray().RemoveAt(1))));
        Assert.NotEmpty(Findings(Mutated(f => f["members"] = new JsonArray("someone"))));
        Assert.NotEmpty(Findings(Mutated(f => f["assignment"] = "users")));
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
                findings.Add($"unexpected key '{key}' (no members, assignment, privileges or roles are declared here)");

        void Expect(string key, string expected)
        {
            if (!string.Equals(Text(file, key), expected, StringComparison.Ordinal))
                findings.Add($"'{key}' must be '{expected}', is '{Text(file, key)}'");
        }

        Expect("teamName", IpRecordOwnerTeam.DefaultOwnerTeamName);
        Expect("roleName", RoleName);
        Expect("businessUnit", "customer");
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
                findings.Add($"table '{name}' is not an IP owner table");
            else if (!string.Equals(Text(table, "privilegeName"), privilege, StringComparison.Ordinal))
                findings.Add($"table '{name}' must hold exactly '{privilege}', holds '{Text(table, "privilegeName")}'");
            if (string.IsNullOrWhiteSpace(Text(table, "reason")))
                findings.Add($"table '{name}' has no reason");
            if (string.IsNullOrWhiteSpace(Text(table, "evidence")))
                findings.Add($"table '{name}' has no evidence");
        }

        if (seen.Count != seen.Distinct(StringComparer.Ordinal).Count())
            findings.Add("a table is listed twice");
        foreach (var missing in ReadPrivileges.Keys.Except(seen, StringComparer.Ordinal))
            findings.Add($"table '{missing}' is missing");

        return findings;
    }
}
