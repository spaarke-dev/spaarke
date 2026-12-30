// P3 (H11c) — the two embedded files are the repository files (linked, never copied), each parser fails closed, and the
// Billing Administrator role step can never create a role (P3 build decision 5).

using System.Reflection;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.BillingAdminRole;

public sealed class BillingAdminRoleEmbeddedFilesTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var gitMarker = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker)) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"Could not locate the repo root walking up from '{AppContext.BaseDirectory}'.");
    }

    private static byte[] Embedded(string resourceName)
    {
        using var stream = typeof(BillingAdminRoleGrants).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Resource '{resourceName}' is not embedded.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string GrantsFile() => File.ReadAllText(Path.Combine(RepoRoot(), "config", "billing-admin-role-grants.json"));

    private static string AncestorsFile() => File.ReadAllText(Path.Combine(RepoRoot(), "config", "bff-required-ancestors.json"));

    // ------------------------------------------------------------------ the grants file

    [Fact]
    public void TheEmbeddedGrants_AreTheRepositoryFile_ByteForByte()
    {
        Embedded(BillingAdminRoleGrants.EmbeddedResourceName).Should()
            .Equal(File.ReadAllBytes(Path.Combine(RepoRoot(), "config", "billing-admin-role-grants.json")), "the csproj links the ONE file");
    }

    [Fact]
    public void TheEmbeddedGrants_ParseToTheScriptsValues()
    {
        var g = BillingAdminRoleGrants.Embedded;

        g.RoleId.Should().Be(Guid.Parse("810926e0-a97c-44ea-9891-e80dadef73f0"));
        g.RoleName.Should().Be("Spaarke Billing Administrator");
        g.AdminTables.Select(t => t.SchemaName).Should().Equal("sprk_ruleset", "sprk_Policy", "sprk_PolicyVersion");
        g.AdminVerbs.Should().Contain(("Read", "Deep"));
        g.AdminVerbs.Select(v => v.Verb).Should().NotContain(["Delete", "Assign", "Share"]);
        g.RateCardGrants.Should().BeEquivalentTo([
            new BillingAdminRateCardGrant("sprk_ratecard", "sprk_ratecard", "Create", "Basic"),
            new BillingAdminRateCardGrant("sprk_ratecardrate", "sprk_ratecardrate", "Create", "Basic"),
            new BillingAdminRateCardGrant("sprk_timekeeper", "sprk_Timekeeper", "Create", "Basic"),
        ]);
        g.CoreUserRoleName.Should().Be("Spaarke Core User");
        g.CoreUserGrants.Should().BeEquivalentTo([
            new BillingAdminTableGrant("sprk_procedure", "Read", "Global"),
            new BillingAdminTableGrant("sprk_procedureversion", "Read", "Global"),
        ]);
        g.StripRoleNames.Should().Equal("Spaarke Core User", "Spaarke Basic User");
        g.StripPrivilegeName.Should().Be("prvReadsprk_ruleset");
        g.StripSourceDepth.Should().Be("Deep");
        g.ProcedureTables.Should().Equal("sprk_procedure", "sprk_procedureversion", "sprk_procedureassignment");
        g.StoredFileTable.Should().Be("sprk_storedfile");
        g.PlatformDefaults.Should().Contain("prvReadPluginAssembly");
    }

    public static TheoryData<string> GrantsBreaks() => new()
    {
        "role.id", "adminVerbs-depth", "adminVerbs-verb", "coreUser", "ruleSetReadStrip.sourceDepth", "storedFile-missing",
        "rateCardGrants", "rateCardGrants-schemaName", "rateCardGrants-verb", "rateCardGrants-depth",
    };

    [Theory]
    [MemberData(nameof(GrantsBreaks))]
    public void AMalformedGrantsFile_IsRefused(string breakage)
    {
        var root = JsonNode.Parse(GrantsFile())!.AsObject();
        switch (breakage)
        {
            case "role.id": root["role"]!["id"] = "not-a-guid"; break;
            case "adminVerbs-depth": root["adminVerbs"]![0]!["depth"] = "Everywhere"; break;
            case "adminVerbs-verb": root["adminVerbs"]![0]!["verb"] = "Destroy"; break;
            case "rateCardGrants": root.Remove("rateCardGrants"); break;
            case "rateCardGrants-schemaName": root["rateCardGrants"]![2]!.AsObject().Remove("schemaName"); break;
            case "rateCardGrants-verb": root["rateCardGrants"]![0]!["verb"] = "Publish"; break;
            case "rateCardGrants-depth": root["rateCardGrants"]![0]!["depth"] = "Everywhere"; break;
            case "coreUser": root.Remove("coreUser"); break;
            case "ruleSetReadStrip.sourceDepth": root["ruleSetReadStrip"]!["sourceDepth"] = "Deepest"; break;
            case "storedFile-missing":
                var tables = root["placementCheckTables"]!.AsArray();
                tables.Remove(tables.Single(t => (string?)t!["kind"] == "storedFile"));
                break;
        }

        var parse = () => BillingAdminRoleGrants.Parse(root.ToJsonString());

        parse.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheUnchangedGrantsFile_Parses()
    {
        // Must-not-fire control for the theory above.
        var parse = () => BillingAdminRoleGrants.Parse(JsonNode.Parse(GrantsFile())!.ToJsonString());
        parse.Should().NotThrow();
    }

    // ------------------------------------------------------------------ the required-ancestors config

    [Fact]
    public void TheEmbeddedRequiredAncestors_AreTheRepositoryFile_ByteForByte()
    {
        Embedded(BffRequiredAncestorsConfig.EmbeddedResourceName).Should()
            .Equal(File.ReadAllBytes(Path.Combine(RepoRoot(), "config", "bff-required-ancestors.json")), "the csproj links the ONE file");
        BffRequiredAncestorsConfig.Embedded.Ancestors.Should()
            .ContainKey(BffRequiredAncestorsConfig.PlacementJobName)
            .WhoseValue.Should().Be("e92d5898167646344595fe9b430612a83c5fd1d5", "#3786's merge commit (uac-r2 ruling 5)");
    }

    public static TheoryData<string> AncestorBreaks() => new() { "schemaVersion", "empty", "duplicate", "short-sha", "upper-sha" };

    [Theory]
    [MemberData(nameof(AncestorBreaks))]
    public void AMalformedRequiredAncestorsConfig_IsRefused(string breakage)
    {
        var root = JsonNode.Parse(AncestorsFile())!.AsObject();
        var list = root["ancestors"]!.AsArray();
        switch (breakage)
        {
            case "schemaVersion": root["schemaVersion"] = 2; break;
            case "empty": list.Clear(); break;
            case "duplicate": list.Add(list[0]!.DeepClone()); break;
            case "short-sha": list[0]!["sha"] = "e92d589816"; break;
            case "upper-sha": list[0]!["sha"] = "E92D5898167646344595FE9B430612A83C5FD1D5"; break;
        }

        var parse = () => BffRequiredAncestorsConfig.Parse(root.ToJsonString());

        parse.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheUnchangedRequiredAncestorsConfig_Parses()
    {
        var parse = () => BffRequiredAncestorsConfig.Parse(AncestorsFile());
        parse.Should().NotThrow();
    }

    // ------------------------------------------------------------------ never creates a role

    private static readonly string[] CreateTokens = ["CreateRole", "AddSolutionComponent", "HttpMethod.Post", "PostAsync", "CreateTeam", "CreateBusinessUnit"];

    [Fact]
    public void TheRoleStepsSeam_HasNoCreateMember()
    {
        var members = typeof(IBillingAdminRoleDataverse).GetMethods().Select(m => m.Name).ToList();

        members.Should().NotContain(m => m.StartsWith("Create", StringComparison.Ordinal) || m.Contains("Solution", StringComparison.Ordinal),
            "L2 never creates the Billing Administrator role (P3 build decision 5)");
        members.Where(IsWrite).Should().BeEquivalentTo(["AddPrivilegesAsync", "RemovePrivilegeAsync"], "the script's own planned changes only");
    }

    [Fact]
    public void TheNoCreateCheck_WouldFireOnH7bsSeam()
    {
        // Must-fire control: the same check rejects the wide seam H11c deliberately does not take.
        typeof(ISecureRecordSetupDataverse).GetMethods().Select(m => m.Name)
            .Should().Contain(m => m.StartsWith("Create", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRoleStepsSource_NamesNoCreateCall()
    {
        var folder = Path.Combine(RepoRoot(), "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core", "Handlers", "BillingAdminRole");
        var files = Directory.GetFiles(folder, "*.cs");
        files.Should().NotBeEmpty();

        var hits = files
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(l => !l.Text.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.Text.TrimStart().StartsWith("///", StringComparison.Ordinal))
            .Where(l => CreateTokens.Any(t => l.Text.Contains(t, StringComparison.Ordinal)))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        hits.Should().BeEmpty("the Billing Administrator role arrives only with the SpaarkeMaster import");
    }

    [Fact]
    public void TheSourceScan_WouldFireOnACreateCall()
    {
        // Must-fire control for the scan's token list.
        const string line = "        await _dataverse.CreateRoleAsync(target, name, rootBu, ct);";
        CreateTokens.Any(t => line.Contains(t, StringComparison.Ordinal)).Should().BeTrue();
    }

    private static bool IsWrite(string member)
        => member.StartsWith("Add", StringComparison.Ordinal) || member.StartsWith("Remove", StringComparison.Ordinal)
           || member.StartsWith("Set", StringComparison.Ordinal) || member.StartsWith("Update", StringComparison.Ordinal)
           || member.StartsWith("Delete", StringComparison.Ordinal) || member.StartsWith("Assign", StringComparison.Ordinal)
           || member.StartsWith("Associate", StringComparison.Ordinal) || member.StartsWith("Create", StringComparison.Ordinal);
}
