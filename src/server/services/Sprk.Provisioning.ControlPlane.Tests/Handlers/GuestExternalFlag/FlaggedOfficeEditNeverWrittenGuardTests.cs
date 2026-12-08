// -----------------------------------------------------------------------------
// FlaggedOfficeEditNeverWrittenGuardTests.cs
//
// P2-C — pins on what L2 writes to a stamp BFF (uac-r2's rule, P2 build decisions):
//
//   1. ExternalAccess__FlaggedOfficeEdit__Enabled is NEVER written by L2 (held until #3861; a person turns it on per
//      deployment guide §7.7 step 8). Two scans:
//        a. the H4b catalog (scripts/canonical-secret-catalog/manifest.yaml and everything the generator emits) never
//           names it — H4b writes every manifest entry on every stamp;
//        b. no L2 production source names it in CODE outside ExternalAccessSwitches.cs, where it is a read-only constant
//           (comments may mention it).
//   2. H11b's switch set is exactly the three switches, and the H4b catalog names none of them (design decision 1: the
//      flag step writes them, behind its freshness and field-security checks; H4b would write them on every stamp).
//
// Each scan has a must-fire seed and a must-not-fire control. (H11bGuestExternalFlagHandlerTests' FakeSettings also
// fails any write that names more than the three switches, on every handler path.)
// -----------------------------------------------------------------------------

using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.GuestExternalFlag;

public sealed class FlaggedOfficeEditNeverWrittenGuardTests
{
    private const string AllowedSourceFile = "ExternalAccessSwitches.cs";

    // Any spelling of the setting: ExternalAccess__FlaggedOfficeEdit__Enabled, ExternalAccess:FlaggedOfficeEdit:Enabled, a
    // constant built from "FlaggedOfficeEdit".
    private static readonly Regex OfficeEditToken = new(@"(?i)FlaggedOfficeEdit", RegexOptions.CultureInvariant);

    // ---- 1a. the H4b catalog ----------------------------------------------------------------------------------------

    [Fact]
    public void TheH4bCatalog_AndItsGeneratedOutputs_NeverNameTheOfficeEditSetting()
        => CatalogHits(CatalogFiles(), OfficeEditToken).Should().BeEmpty(
            "ExternalAccess__FlaggedOfficeEdit__Enabled is never written by L2 (held until #3861); a person turns it on " +
            "with the owner's go (deployment guide §7.7 step 8)");

    [Fact]
    public void CatalogRule_FiresOnAManifestEntryThatWritesIt()
    {
        const string seed = "per_env_settings:\n  - key: 'ExternalAccess__FlaggedOfficeEdit__Enabled'\n    per_env_source: 'literal'\n" +
                            "    literal_value: 'true'\n";
        CatalogHits([("manifest.yaml", seed)], OfficeEditToken).Should().ContainSingle("must-fire seed");
        CatalogHits([("Configure.generated.ps1", "    \"ExternalAccess:FlaggedOfficeEdit:Enabled=true\",")], OfficeEditToken)
            .Should().ContainSingle("must-fire seed (the ':' spelling)");
    }

    [Fact]
    public void CatalogRule_DoesNotFireOnAnotherExternalAccessSetting()
    {
        const string control = "  - key: 'ExternalAccess__CustomerBusinessUnitId'\n    per_env_source: 'from-h10-output:customer_business_unit_id'\n";
        CatalogHits([("manifest.yaml", control)], OfficeEditToken).Should().BeEmpty("must-not-fire control");
    }

    // ---- 1b. L2 production source -----------------------------------------------------------------------------------

    [Fact]
    public void NoL2ProductionCode_NamesTheOfficeEditSetting_OutsideTheReadOnlyConstant()
    {
        var files = L2ProductionSourceFiles().Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
        files.Should().Contain(f => f.Item1 == AllowedSourceFile, "the scan must see the constant's file");

        SourceHits(files).Should().BeEmpty(
            "only ExternalAccessSwitches names the Office-edit setting (read at the re-run gate, never written)");
    }

    [Theory]
    [InlineData("settings[\"ExternalAccess__FlaggedOfficeEdit__Enabled\"] = \"true\";")]
    [InlineData("var names = new[] { ExternalAccessSwitches.FlaggedOfficeEditNeverWritten };")]
    [InlineData("    [\"ExternalAccess:FlaggedOfficeEdit:Enabled\"] = bool.TrueString,")]
    public void SourceRule_FiresOnCodeNamingIt_InAnotherFile(string seed)
        => SourceHits([("H4bBulkAppSettingsHandler.cs", seed)]).Should().ContainSingle("must-fire seed: {0}", seed);

    [Theory]
    [InlineData("// ExternalAccess__FlaggedOfficeEdit__Enabled is never written by L2 (held until #3861).")]
    [InlineData("/// <summary>Never writes ExternalAccess__FlaggedOfficeEdit__Enabled.</summary>")]
    [InlineData("var placement = ExternalAccessSwitches.FlaggedUserPlacementWrites;")]
    public void SourceRule_DoesNotFireOnAComment_OrAnotherSwitch(string control)
        => SourceHits([("H4bBulkAppSettingsHandler.cs", control)]).Should().BeEmpty("must-not-fire control: {0}", control);

    [Fact]
    public void SourceRule_DoesNotFireInTheConstantsFile()
        => SourceHits([(AllowedSourceFile, "public const string X = \"ExternalAccess__FlaggedOfficeEdit__Enabled\";")])
            .Should().BeEmpty("must-not-fire control: the read-only constant");

    // ---- 2. the switch set ------------------------------------------------------------------------------------------

    [Fact]
    public void H11bWritesExactlyTheThreeSwitches_AndNeverTheOfficeEditSetting()
    {
        ExternalAccessSwitches.WrittenByL2.Should().BeEquivalentTo(
            "ExternalAccess__ExternalTeamShare__WritesEnabled",
            "ExternalAccess__ExternalTeamShare__ReownWritesEnabled",
            "ExternalAccess__FlaggedUserPlacement__WritesEnabled");
        ExternalAccessSwitches.WrittenByL2.Should().OnlyHaveUniqueItems();
        ExternalAccessSwitches.WrittenByL2.Should().NotContain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
        ExternalAccessSwitches.FlaggedOfficeEditNeverWritten.Should().Be("ExternalAccess__FlaggedOfficeEdit__Enabled");
        ExternalAccessSwitches.OwnerGoSettings.Should().BeEquivalentTo(
            ExternalAccessSwitches.WrittenByL2.Append(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten));
    }

    [Fact]
    public void TheH4bCatalog_NamesNoneOfTheThreeSwitches()
    {
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            var token = new Regex(Regex.Escape(name).Replace("__", "(__|:)", StringComparison.Ordinal), RegexOptions.CultureInvariant);
            CatalogHits(CatalogFiles(), token).Should().BeEmpty(
                $"{name} is written by H11b only on a proven-fresh, field-secured stamp; H4b would write it on every stamp");
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static List<string> CatalogHits(IEnumerable<(string Name, string Text)> files, Regex token)
        => files.SelectMany(f => f.Text.Split('\n').Select((line, i) => (f.Name, line, i)))
            .Where(x => token.IsMatch(x.line))
            .Select(x => $"{x.Name}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

    private static List<string> SourceHits(IEnumerable<(string Name, string Text)> files)
        => files.Where(f => !string.Equals(f.Name, AllowedSourceFile, StringComparison.Ordinal))
            .SelectMany(f => f.Text.Split('\n').Select((line, i) => (f.Name, line, i)))
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && OfficeEditToken.IsMatch(x.line))
            .Select(x => $"{x.Name}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

    private static IEnumerable<(string Name, string Text)> CatalogFiles()
    {
        var catalog = Path.Combine(RepoRoot(), "scripts", "canonical-secret-catalog");
        var manifest = Path.Combine(catalog, "manifest.yaml");
        File.Exists(manifest).Should().BeTrue("the scan must see the H4b manifest");
        var generated = Directory.EnumerateFiles(Path.Combine(catalog, "generated"), "*", SearchOption.AllDirectories).ToList();
        generated.Should().NotBeEmpty("the scan must see the generator's outputs");
        return generated.Prepend(manifest).Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
    }

    private static IEnumerable<string> L2ProductionSourceFiles()
    {
        var services = Path.Combine(RepoRoot(), "src", "server", "services");
        var projects = Directory.EnumerateDirectories(services, "Sprk.Provisioning.ControlPlane*", SearchOption.TopDirectoryOnly)
            .Where(d => !d.EndsWith(".Tests", StringComparison.Ordinal))
            .ToList();
        projects.Should().HaveCountGreaterThanOrEqualTo(3, "the scan must see the L2 projects");
        var sep = Path.DirectorySeparatorChar;
        return projects
            .SelectMany(p => Directory.EnumerateFiles(p, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal))
            .ToList();
    }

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
}
