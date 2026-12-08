// -----------------------------------------------------------------------------
// ExternalCollaboratorsBusinessUnitPinTests.cs
//
// #3780 (owner decision OQ-1 (a), 2026-12-06). H7b leaves the External Collaborators unit's default team out of every
// field-security profile, finding the unit by SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName. That name is
// tied here to the unit's one definition, businessUnit.name in config/external-collaborator-role.json (unified-access-control-r2
// task 191d), and to the BFF's ExternalCollaboratorPlacement.BusinessUnitName (read as source text: the ControlPlane takes no
// compile reference to the BFF). A rename in either place fails here instead of H7b silently adding the team to the reader
// profiles on a stamp. The controls feed the SAME extraction a renamed sample, so a broken parse or regex fails too.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class ExternalCollaboratorsBusinessUnitPinTests
{
    private const string Pinned = SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName;

    [Fact]
    public void ThePin_MatchesTheConfigFilesBusinessUnitName()
    {
        NameFromConfig(File.ReadAllText(Path.Combine(RepoRoot(), "config", "external-collaborator-role.json")))
            .Should().Be(Pinned, "config/external-collaborator-role.json is the one definition of the unit (task 191d)");
    }

    [Fact]
    public void ThePin_MatchesTheBffsPlacementConstant()
    {
        NameFromBffSource(File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "api", "Sprk.Bff.Api", "Services",
                "ExternalAccess", "ExternalCollaboratorPlacement.cs")))
            .Should().Be(Pinned, "the BFF places flagged users in the unit of this name");
    }

    [Fact]
    public void ThePinControl_ARenamedConfig_IsReadAndFailsTheComparison()
    {
        // Must-fire control through the real extraction: it reads the renamed name, which is not the pin.
        const string renamed = """{ "schemaVersion": 1, "businessUnit": { "name": "External Partners", "parent": "root" } }""";

        NameFromConfig(renamed).Should().Be("External Partners").And.NotBe(Pinned);
    }

    [Fact]
    public void ThePinControl_ARenamedBffConstant_IsReadAndFailsTheComparison()
    {
        const string renamed = """
            internal static class ExternalCollaboratorPlacement
            {
                internal const string BusinessUnitName = "External Partners";
                internal const string RoleName = "Spaarke External Collaborator";
            }
            """;

        NameFromBffSource(renamed).Should().Be("External Partners").And.NotBe(Pinned);
    }

    /// <summary><c>businessUnit.name</c> of an external-collaborator-role.json document.</summary>
    private static string? NameFromConfig(string json)
    {
        using var config = JsonDocument.Parse(json);
        return config.RootElement.GetProperty("businessUnit").GetProperty("name").GetString();
    }

    /// <summary>The value of <c>internal const string BusinessUnitName</c> in ExternalCollaboratorPlacement's source.</summary>
    private static string NameFromBffSource(string source)
    {
        var match = Regex.Match(source, @"internal const string BusinessUnitName = ""([^""]+)"";");
        match.Success.Should().BeTrue("ExternalCollaboratorPlacement.BusinessUnitName was not found");
        return match.Groups[1].Value;
    }

    private static string RepoRoot()
    {
        // A worktree's .git is a FILE; a regular checkout's is a directory.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }
        }
        throw new DirectoryNotFoundException($"No repository root above {AppContext.BaseDirectory}.");
    }
}
