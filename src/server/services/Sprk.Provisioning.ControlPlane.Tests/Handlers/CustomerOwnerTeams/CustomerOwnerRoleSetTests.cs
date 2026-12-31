// -----------------------------------------------------------------------------
// CustomerOwnerRoleSetTests.cs
//
// #2429 (H7c) — L2's reader of the declared customer owner role files: the embedded resources are the repository's config
// files (the csproj links the ONE file, never a copy), they are exactly the files scripts/Set-CustomerOwnerTeams.ps1 reads
// ($DeclaredRoleFiles, in its order: the owner teams and the directly assigned Billing Rule Reader), and every document
// the script's Read-Config refuses is refused here too — with must-not-fire controls for each kind of file.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.CustomerOwnerTeams;

public sealed class CustomerOwnerRoleSetTests
{
    [Fact]
    public void EmbeddedFiles_AreExactlyTheFilesTheScriptReads_InItsOrder()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "Set-CustomerOwnerTeams.ps1"));

        ScriptDeclaredRoleFiles(script).Should().Equal(
            CustomerOwnerRoleSet.Embedded.Definitions.Select(d => d.File),
            "H7c and the script must set up the same teams and roles — a file added to one and not the other is drift");
        CustomerOwnerRoleSet.Embedded.Definitions.Select(d => d.File).Should().Equal(
            CustomerOwnerRoleSet.RestrictedContentFile, CustomerOwnerRoleSet.CustomerConfigurationFile, CustomerOwnerRoleSet.BillingRuleReaderFile,
            CustomerOwnerRoleSet.IpOwnerFile);
    }

    [Theory]
    [InlineData(CustomerOwnerRoleSet.RestrictedContentFile)]
    [InlineData(CustomerOwnerRoleSet.CustomerConfigurationFile)]
    [InlineData(CustomerOwnerRoleSet.BillingRuleReaderFile)]
    [InlineData(CustomerOwnerRoleSet.IpOwnerFile)]
    public void EachEmbeddedDefinition_IsTheRepositoryFile(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "config", file)));
        var root = doc.RootElement;
        var embedded = CustomerOwnerRoleSet.Embedded.Definitions.Single(d => d.File == file);

        embedded.TeamName.Should().Be(root.TryGetProperty("teamName", out var team) ? team.GetString() : null);
        embedded.RoleName.Should().Be(root.GetProperty("roleName").GetString());
        embedded.Depth.Should().Be(root.GetProperty("depth").GetString());
        embedded.Assignment.Should().Be(root.TryGetProperty("assignment", out var assignment) ? assignment.GetString() : CustomerOwnerRoleSet.TeamAssignment);
        embedded.HolderPrivilege.Should().Be(root.TryGetProperty("holderPrivilege", out var holder) ? holder.GetString() : null);
        embedded.RequiresOrgSetting.Should().Be(root.TryGetProperty("requiresOrgSetting", out var org) ? org.GetString() : null);
        embedded.Tables.Should().Equal(
            root.GetProperty("tables").EnumerateArray().Select(t => new CustomerOwnerRoleTable(
                t.GetProperty("logicalName").GetString()!, t.GetProperty("privilegeName").GetString()!)),
            "the csproj links the ONE file — never a copy");
    }

    [Fact]
    public void EmbeddedSet_NamesTheOwnerTeams_AndTheDirectlyAssignedRole()
    {
        var set = CustomerOwnerRoleSet.Embedded;

        set.RestrictedContent.TeamName.Should().Be("Spaarke Restricted Content Owners");
        set.RestrictedContent.RoleName.Should().Be("Restricted Content Owner");
        set.CustomerConfiguration.TeamName.Should().Be("Spaarke Customer Configuration Owners");
        set.CustomerConfiguration.RoleName.Should().Be("Customer Configuration Owner");
        set.BillingRuleReader.RoleName.Should().Be("Billing Rule Reader");
        set.BillingRuleReader.IsAssignedToUsers.Should().BeTrue();
        set.BillingRuleReader.TeamName.Should().BeNull("no team holds it");
        set.BillingRuleReader.Depth.Should().Be("Deep");
        set.BillingRuleReader.RequiresOrgSetting.Should().Be(CustomerOwnerRoleSet.CrossUnitOrgSetting);
        // IP task 038: the memberless IP owner team, Read at Basic on the ten IP tables, last in the script's order.
        set.IpOwner.TeamName.Should().Be("Spaarke IP Record Owners");
        set.IpOwner.RoleName.Should().Be("IP Record Owner");
        set.IpOwner.IsAssignedToUsers.Should().BeFalse();
        set.IpOwner.Depth.Should().Be("Basic");
        set.IpOwner.Tables.Should().HaveCount(10).And.OnlyContain(t => t.LogicalName.StartsWith("sprk_ip", StringComparison.Ordinal));
        set.TeamDefinitions.Should().Equal(set.RestrictedContent, set.CustomerConfiguration, set.IpOwner);
        set.UserDefinitions.Should().Equal(set.BillingRuleReader);
        set.DirectMessageOwnerRoleName.Should().Be("Direct Message Owner");
        set.SetHash().Should().MatchRegex("^[0-9a-f]{64}$");
    }

    // ------------------------------------------------------------ owner-team files (assignment absent or 'team')

    public static TheoryData<string, string> BadDocuments() => new()
    {
        { "schemaVersion 2", Doc(schemaVersion: "2") },
        { "access Write", Doc(access: "Write") },
        { "depth Global", Doc(depth: "Global") },
        { "depth Deep", Doc(depth: "Deep") },
        { "businessUnit root", Doc(businessUnit: "root") },
        { "no teamName", Doc(teamName: "") },
        { "no roleName", Doc(roleName: "") },
        { "no tables", Doc(tables: "") },
        { "duplicate table", Doc(tables: Entry("sprk_a", "prvReadsprk_A") + "," + Entry("SPRK_A", "prvReadsprk_A")) },
        { "entry without evidence", Doc(tables: "{\"logicalName\":\"sprk_a\",\"privilegeName\":\"p\",\"reason\":\"r\"}") },
        { "entry without privilegeName", Doc(tables: "{\"logicalName\":\"sprk_a\",\"reason\":\"r\",\"evidence\":\"e\"}") },
        { "a membership (the retired member team)", Doc(extra: "\"membership\":\"x\",") },
        { "a memberPrivilege", Doc(extra: "\"memberPrivilege\":\"x\",") },
        { "a team with a holderPrivilege", Doc(extra: "\"holderPrivilege\":\"prvWritesprk_ruleset\",") },
        { "a team with isinherited", Doc(extra: "\"isinherited\":0,") },
        { "a team with requiresOrgSetting", Doc(extra: "\"requiresOrgSetting\":\"EnableOwnershipAcrossBusinessUnits\",") },
        { "an unknown assignment", Doc(extra: "\"assignment\":\"group\",") },
        { "not JSON", "{ nope" },
    };

    [Theory]
    [MemberData(nameof(BadDocuments))]
    public void BadDocument_IsRefused(string because, string json)
    {
        var act = () => CustomerOwnerRoleSet.Parse(json, Doc(teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")), Users(), Ip(), Direct());

        act.Should().Throw<InvalidOperationException>(because);
    }

    [Theory]
    [InlineData("team", "T1", "R2", "sprk_b")]
    [InlineData("team in another case", "t1", "R2", "sprk_b")]
    [InlineData("role", "T2", "R1", "sprk_b")]
    [InlineData("table", "T2", "R2", "sprk_a")]
    public void TheTwoTeamFiles_MayNotShareATeamARoleOrATable(string because, string team, string role, string table)
    {
        var act = () => CustomerOwnerRoleSet.Parse(Doc(), Doc(teamName: team, roleName: role, tables: Entry(table, "prvRead" + table)), Users(), Ip(), Direct());

        act.Should().Throw<InvalidOperationException>(because);
    }

    [Theory]
    [InlineData("an invalid IP file", "IP Owners", "IP Owner", "sprk_ipx", "Deep")]
    [InlineData("the first file's team", "T1", "IP Owner", "sprk_ipx", "Basic")]
    [InlineData("the second file's role", "IP Owners", "R2", "sprk_ipx", "Basic")]
    [InlineData("the first file's table", "IP Owners", "IP Owner", "sprk_a", "Basic")]
    public void TheIpFile_IsReadByTheSameRules(string because, string team, string role, string table, string depth)
    {
        var act = () => CustomerOwnerRoleSet.Parse(Doc(), Doc(teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")), Users(),
            Doc(teamName: team, roleName: role, tables: Entry(table, "prvRead" + table), depth: depth), Direct());

        act.Should().Throw<InvalidOperationException>(because);
    }

    [Fact]
    public void GoodDocuments_AreAccepted_PositiveControl()
    {
        var set = CustomerOwnerRoleSet.Parse(
            Doc(), Doc(extra: "\"assignment\":\"team\",", teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")), Users(), Ip(), Direct());

        set.Definitions.Select(d => d.TeamName).Should().Equal("T1", "T2", null, "IP Owners");
        set.Definitions.Select(d => d.Assignment).Should().Equal("team", "team", "users", "team");
    }

    // ------------------------------------------------------------ the directly assigned role (assignment 'users')

    public static TheoryData<string, string> BadUsersDocuments() => new()
    {
        { "depth Global", Users(depth: "Global") },
        { "depth Basic", Users(depth: "Basic") },
        { "depth deep (case)", Users(depth: "deep") },
        { "a teamName", Users(extra: "\"teamName\":\"Billing Admins\",") },
        { "isinherited 1", Users(isInherited: "1") },
        { "isinherited absent", Users(isInherited: null) },
        { "no holderPrivilege", Users(holderPrivilege: null) },
        { "a blank holderPrivilege", Users(holderPrivilege: "") },
        { "another org setting", Users(requiresOrgSetting: "EnableSomethingElse") },
        { "no org setting", Users(requiresOrgSetting: null) },
        { "a membership", Users(extra: "\"membership\":\"x\",") },
        { "businessUnit root", Users(businessUnit: "root") },
        { "access Write", Users(access: "Write") },
        { "assignment Users (case)", Users(assignment: "Users") },
    };

    [Theory]
    [MemberData(nameof(BadUsersDocuments))]
    public void BadUsersDocument_IsRefused(string because, string json)
    {
        var act = () => CustomerOwnerRoleSet.Parse(Doc(), Doc(teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")), json, Ip(), Direct());

        act.Should().Throw<InvalidOperationException>(because);
    }

    [Fact]
    public void TheDirectlyAssignedRole_MayReadAnOwnerTeamsTable_ButMayNotShareItsRoleName()
    {
        // Must-not-fire: sprk_policy is the restricted-content team's table and the Billing Rule Reader's (089d).
        var shared = CustomerOwnerRoleSet.Parse(Doc(), Doc(teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")),
            Users(tables: Entry("sprk_a", "prvReadsprk_A")), Ip(), Direct());
        shared.BillingRuleReader.Tables.Single().LogicalName.Should().Be("sprk_a");

        // Must-fire: a role is declared once, across every file.
        var act = () => CustomerOwnerRoleSet.Parse(Doc(), Doc(teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")),
            Users(roleName: "r1"), Ip(), Direct());
        act.Should().Throw<InvalidOperationException>().WithMessage("*same roleName*");
    }

    // ------------------------------------------------------------ the Direct-message file (its role name only)

    public static TheoryData<string, string> BadDirectDocuments() => new()
    {
        { "businessUnit customer", Direct(businessUnit: "customer") },
        { "depth Deep", Direct(depth: "Deep") },
        { "no roleName", Direct(roleName: "") },
        { "schemaVersion 2", Direct(schemaVersion: "2") },
    };

    [Theory]
    [MemberData(nameof(BadDirectDocuments))]
    public void BadDirectDocument_IsRefused(string because, string json)
    {
        var act = () => CustomerOwnerRoleSet.Parse(Doc(), Doc(teamName: "T2", roleName: "R2", tables: Entry("sprk_b", "prvReadsprk_B")), Users(), Ip(), json);

        act.Should().Throw<InvalidOperationException>(because);
    }

    // ------------------------------------------------------------ helpers

    /// <summary>The single-quoted file names of the script's <c>$DeclaredRoleFiles = @( … )</c> assignment, in order.</summary>
    private static IReadOnlyList<string> ScriptDeclaredRoleFiles(string script)
    {
        var match = Regex.Match(script, @"(?m)^\$DeclaredRoleFiles\s*=\s*@\((?<body>[^)]*)\)");
        match.Success.Should().BeTrue("the script declares its role files in one $DeclaredRoleFiles = @( … ) assignment");
        return Regex.Matches(match.Groups["body"].Value, "'([^']*)'").Select(m => m.Groups[1].Value).ToArray();
    }

    private static string Entry(string table, string privilege)
        => $"{{\"logicalName\":\"{table}\",\"privilegeName\":\"{privilege}\",\"reason\":\"r\",\"evidence\":\"e\"}}";

    private static string Doc(
        string schemaVersion = "1", string access = "Read", string depth = "Basic", string businessUnit = "customer",
        string teamName = "T1", string roleName = "R1", string? tables = null, string extra = "")
        => $"{{\"schemaVersion\":{schemaVersion},{extra}\"teamName\":\"{teamName}\",\"roleName\":\"{roleName}\"," +
           $"\"businessUnit\":\"{businessUnit}\",\"access\":\"{access}\",\"depth\":\"{depth}\"," +
           $"\"tables\":[{tables ?? Entry("sprk_a", "prvReadsprk_A")}]}}";

    private static string Ip()
        => Doc(teamName: "IP Owners", roleName: "IP Owner", tables: Entry("sprk_ipx", "prvReadsprk_ipx"));

    private static string Users(
        string assignment = "users", string depth = "Deep", string? isInherited = "0", string? holderPrivilege = "prvWritesprk_ruleset",
        string? requiresOrgSetting = "EnableOwnershipAcrossBusinessUnits", string businessUnit = "customer", string access = "Read",
        string roleName = "Billing Rule Reader", string? tables = null, string extra = "")
        => "{\"schemaVersion\":1," + extra +
           $"\"roleName\":\"{roleName}\",\"assignment\":\"{assignment}\",\"businessUnit\":\"{businessUnit}\",\"access\":\"{access}\"," +
           $"\"depth\":\"{depth}\"," +
           (isInherited is null ? "" : $"\"isinherited\":{isInherited},") +
           (holderPrivilege is null ? "" : $"\"holderPrivilege\":\"{holderPrivilege}\",") +
           (requiresOrgSetting is null ? "" : $"\"requiresOrgSetting\":\"{requiresOrgSetting}\",") +
           $"\"tables\":[{tables ?? Entry("sprk_c", "prvReadsprk_C")}]}}";

    private static string Direct(
        string schemaVersion = "1", string businessUnit = "direct", string depth = "Basic", string roleName = "Direct Message Owner")
        => $"{{\"schemaVersion\":{schemaVersion},\"teamName\":\"Direct Owners\",\"roleName\":\"{roleName}\"," +
           $"\"businessUnit\":\"{businessUnit}\",\"access\":\"Read\",\"depth\":\"{depth}\",\"tables\":[{Entry("sprk_d", "prvReadsprk_D")}]}}";

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("Repository root (Spaarke.sln) not found.");
    }
}
