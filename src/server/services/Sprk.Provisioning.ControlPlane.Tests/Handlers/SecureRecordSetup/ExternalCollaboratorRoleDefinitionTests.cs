// -----------------------------------------------------------------------------
// ExternalCollaboratorRoleDefinitionTests.cs
//
// H7b S30 — L2's reader of config/external-collaborator-role.json. The embedded copy IS the repository file (the csproj
// links it, never copies it), the live file parses, and every seeded bad document that Spaarke.ArchTests
// ExternalCollaboratorRoleGuardTests refuses — and that needs no lineage registry — is refused here too (the C# mirror of
// that guard's must-fire list and of its per-never-table theory). The two registry rules ("a registry table left
// undeclared", "a root without AppendTo") stay in the ArchTest, which has the BFF's SecureChildLineage.
// -----------------------------------------------------------------------------

using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class ExternalCollaboratorRoleDefinitionTests
{
    private static string RepoFile() => File.ReadAllText(Path.Combine(RepoRoot(), "config", "external-collaborator-role.json"));

    [Fact]
    public void TheEmbeddedDefinition_IsTheRepositoryFile()
    {
        var fromDisk = ExternalCollaboratorRoleDefinition.Parse(RepoFile());
        var embedded = ExternalCollaboratorRoleDefinition.Embedded;

        fromDisk.SetHash().Should().Be(embedded.SetHash(), "the csproj links the ONE file — never a copy");
        embedded.BusinessUnitName.Should().Be(SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName);
        embedded.RoleName.Should().Be("Spaarke External Collaborator");
        embedded.Never.Should().BeEquivalentTo(ExternalCollaboratorRoleDefinition.NeverTables);
        embedded.Lineage.Should().Contain(g => g.LogicalName == "sprk_matter");
        embedded.Platform.Should().Contain(new ExternalCollaboratorPlatformGrant("prvReadUser", "Local"));
    }

    [Fact]
    public void SetHash_ChangesWithTheFile()
    {
        var live = ExternalCollaboratorRoleDefinition.Parse(RepoFile()).SetHash();
        var fewer = ExternalCollaboratorRoleDefinition.Parse(Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_matter")["access"] = new JsonArray("Read"))).SetHash();

        fewer.Should().NotBe(live, "a change to the file re-runs H7b (the handler's set hash includes it)");
    }

    [Fact]
    public void TheFourP3Tables_AreNeverTables()
    {
        ExternalCollaboratorRoleDefinition.NeverTables.Should().Contain(
            ["sprk_procedure", "sprk_procedureversion", "sprk_procedureassignment", "sprk_storedfile"]);
    }

    /// <summary>Regression (IP tasks 030, 050, 060 added these to the file's never list but not here, so Parse refused the file
    /// and H7b and H11c could not load it): the IP record tables are never tables, as Spaarke.ArchTests ExternalCollaboratorRoleGuardTests pins.</summary>
    [Fact]
    public void TheIpTables_AreNeverTables_AndTheRepositoryFileParses()
    {
        ExternalCollaboratorRoleDefinition.NeverTables.Should().Contain(
        [
            "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership",
            "sprk_iptrademarkclass", "sprk_ipdesignitem", "sprk_iprenewal", "sprk_ipwizardrun",
        ]);
        ExternalCollaboratorRoleDefinition.Parse(RepoFile()).Never.Should().BeEquivalentTo(ExternalCollaboratorRoleDefinition.NeverTables);
    }

    private static string Mutated(Action<JsonObject> change)
    {
        var file = JsonNode.Parse(RepoFile())!.AsObject();
        change(file);
        return file.ToJsonString();
    }

    private static JsonObject EntryFor(JsonObject file, string list, string key, string value) =>
        file[list]!.AsArray().Single(e => e![key]!.GetValue<string>() == value)!.AsObject();

    private static JsonObject Lineage(string table, params string[] access) => new()
    {
        ["logicalName"] = table,
        ["access"] = new JsonArray(access.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray()),
        ["reason"] = "seeded",
    };

    public static TheoryData<string> EachNeverTable()
    {
        var data = new TheoryData<string>();
        foreach (var t in ExternalCollaboratorRoleDefinition.NeverTables)
        {
            data.Add(t);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(EachNeverTable))]
    public void ANeverTable_GivenAnyPrivilege_IsRefused(string table)
    {
        var asLineage = Mutated(f =>
        {
            f["never"]!.AsArray().Remove(EntryFor(f, "never", "logicalName", table));
            f["lineage"]!.AsArray().Add(Lineage(table, "Read"));
        });
        FluentActions.Invoking(() => ExternalCollaboratorRoleDefinition.Parse(asLineage))
            .Should().Throw<InvalidOperationException>().WithMessage($"*'{table}' is a never table the file does not list as never*");

        var asCatalog = Mutated(f => f["catalogs"]!.AsArray().Add(new JsonObject
        {
            ["logicalName"] = table,
            ["access"] = new JsonArray("Read"),
            ["depth"] = "Global",
            ["reason"] = "seeded",
        }));
        FluentActions.Invoking(() => ExternalCollaboratorRoleDefinition.Parse(asCatalog))
            .Should().Throw<InvalidOperationException>().WithMessage($"*lists '{table}' twice*");
    }

    public static TheoryData<string, string, string> MustFire() => new()
    {
        { "lineage at Deep", Mutated(f => f["lineageDepth"] = "Deep"), "*lineageDepth is 'Deep'*" },
        { "lineage at Global", Mutated(f => f["lineageDepth"] = "Global"), "*lineageDepth is 'Global'*" },
        { "one lineage entry at Global", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_matter")["depth"] = "Global"), "*lineage 'sprk_matter' has the field 'depth'*" },
        { "a lineage table as a Global catalog", Mutated(f => f["catalogs"]!.AsArray().Add(new JsonObject { ["logicalName"] = "sprk_memo", ["access"] = new JsonArray("Read"), ["depth"] = "Global", ["reason"] = "x" })), "*lists 'sprk_memo' twice*" },
        { "Share on a lineage table", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_document")["access"]!.AsArray().Add("Share")), "*lineage 'sprk_document' asks for 'Share'*" },
        { "Assign on a lineage table", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_event")["access"]!.AsArray().Add("Assign")), "*lineage 'sprk_event' asks for 'Assign'*" },
        { "Delete on a lineage table", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_todo")["access"]!.AsArray().Add("Delete")), "*lineage 'sprk_todo' asks for 'Delete'*" },
        { "a never table dropped from never", Mutated(f => f["never"]!.AsArray().Remove(EntryFor(f, "never", "logicalName", "sprk_affinity"))), "*'sprk_affinity' is a never table the file does not list as never*" },
        { "a lineage entry without Read", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_memo")["access"] = new JsonArray("AppendTo")), "*lineage 'sprk_memo' has no Read*" },
        { "an access type listed twice", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_memo")["access"] = new JsonArray("Read", "Read")), "*lineage 'sprk_memo' lists an access type twice*" },
        { "a lineage entry without a reason", Mutated(f => EntryFor(f, "lineage", "logicalName", "sprk_memo").Remove("reason")), "*lineage 'sprk_memo' has no reason*" },
        { "prvWriteUser", Mutated(f => f["platform"]!.AsArray().Add(new JsonObject { ["privilegeName"] = "prvWriteUser", ["depth"] = "Local", ["reason"] = "x" })), "*prvWriteUser*could clear sprk_isexternal*" },
        { "prvReadUser at Global", Mutated(f => EntryFor(f, "platform", "privilegeName", "prvReadUser")["depth"] = "Global"), "*'prvReadUser' is at Global, expected Local*" },
        { "prvReadUser missing", Mutated(f => f["platform"]!.AsArray().Remove(EntryFor(f, "platform", "privilegeName", "prvReadUser"))), "*'prvReadUser' is missing*" },
        { "a sprk_ privilege on the platform list", Mutated(f => f["platform"]!.AsArray().Add(new JsonObject { ["privilegeName"] = "prvReadsprk_Invoice", ["depth"] = "Basic", ["reason"] = "x" })), "*'prvReadsprk_Invoice' names a sprk_ table*" },
        { "a platform Share", Mutated(f => f["platform"]!.AsArray().Add(new JsonObject { ["privilegeName"] = "prvShareUserQuery", ["depth"] = "Basic", ["reason"] = "x" })), "*'prvShareUserQuery': the role holds no Share or Assign*" },
        { "a platform Assign", Mutated(f => f["platform"]!.AsArray().Add(new JsonObject { ["privilegeName"] = "prvAssignUserQuery", ["depth"] = "Basic", ["reason"] = "x" })), "*'prvAssignUserQuery': the role holds no Share or Assign*" },
        { "a platform privilege at Deep", Mutated(f => EntryFor(f, "platform", "privilegeName", "prvReadTeam")["depth"] = "Deep"), "*'prvReadTeam' has depth 'Deep'*" },
        { "a platform Delete above Basic", Mutated(f => EntryFor(f, "platform", "privilegeName", "prvDeleteUserEntityUISettings")["depth"] = "Global"), "*'prvDeleteUserEntityUISettings' is a Delete above Basic*" },
        { "a platform privilege listed twice", Mutated(f => f["platform"]!.AsArray().Add(new JsonObject { ["privilegeName"] = "prvReadTeam", ["depth"] = "Local", ["reason"] = "x" })), "*'prvReadTeam' twice*" },
        { "a catalog at Basic", Mutated(f => EntryFor(f, "catalogs", "logicalName", "sprk_mattertype_ref")["depth"] = "Basic"), "*catalog 'sprk_mattertype_ref' is at 'Basic'*" },
        { "a catalog with Write", Mutated(f => EntryFor(f, "catalogs", "logicalName", "sprk_mattertype_ref")["access"]!.AsArray().Add("Write")), "*catalog 'sprk_mattertype_ref' asks for 'Write'*" },
        { "another role name", Mutated(f => f["roleName"] = "Spaarke Core User"), "*roleName is 'Spaarke Core User'*" },
        { "another business unit", Mutated(f => f["businessUnit"]!["name"] = "Secure Record"), "*businessUnit is not 'External Collaborators' under the root*" },
        { "a parent other than the root", Mutated(f => f["businessUnit"]!["parent"] = "Secure Record"), "*businessUnit is not 'External Collaborators' under the root*" },
        { "team-only inheritance", Mutated(f => f["isinherited"] = 0), "*isinherited is not 1*" },
        { "a writer profile allowed on the default team", Mutated(f => f["defaultTeam"]!["readerProfiles"]!.AsArray().Add("Spaarke BFF-Managed Field Writers")), "*defaultTeam.readerProfiles names*" },
        { "a reader profile allowed on the default team", Mutated(f => f["defaultTeam"]!["readerProfiles"]!.AsArray().Add("Spaarke BFF-Managed Field Readers")), "*holds no field-security profile*" },
        { "no Stored File check", Mutated(f => f["defaultTeam"]!["storedFileTables"] = new JsonArray()), "*does not name sprk_storedfile*" },
        { "a table listed twice", Mutated(f => f["lineage"]!.AsArray().Add(Lineage("sprk_memo", "Read"))), "*lists 'sprk_memo' twice*" },
        { "schemaVersion 2", Mutated(f => f["schemaVersion"] = 2), "*schemaVersion is not 1*" },
        { "not JSON", "{ nope", "*not JSON*" },
    };

    [Theory]
    [MemberData(nameof(MustFire))]
    public void ASeededBadDocument_IsRefused(string what, string json, string expected)
    {
        FluentActions.Invoking(() => ExternalCollaboratorRoleDefinition.Parse(json))
            .Should().Throw<InvalidOperationException>(what).WithMessage(expected);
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
