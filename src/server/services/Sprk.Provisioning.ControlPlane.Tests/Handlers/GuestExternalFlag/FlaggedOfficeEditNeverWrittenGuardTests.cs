// -----------------------------------------------------------------------------
// FlaggedOfficeEditNeverWrittenGuardTests.cs
//
// P2-C — pins on what L2 writes to a stamp BFF:
//
//   1. Two settings are SET BY A PERSON, NEVER BY L2 (H4b merges every catalog entry on every run, so an entry would
//      reset a per-environment owner go on the next L2 run):
//        - ExternalAccess__FlaggedOfficeEdit__Enabled — deployment guide §7.7 step 8, an owner go per environment; held
//          until #3861 (uac-r2's rule, P2 build decisions);
//        - EmailDocumentFilingAlignment__WritesEnabled — absent already means report-only in the BFF (#3876); turning
//          it on is a per-environment owner go set by a person, and an L2 run must never reset it.
//      Two scans for each:
//        a. the H4b catalog (scripts/canonical-secret-catalog/manifest.yaml and everything the generator emits) never
//           names it outside a comment line;
//        b. no L2 production source names it in CODE (comments may mention it). The Office-edit setting has one allowed
//           file, ExternalAccessSwitches.cs, where it is a read-only constant (read at H11b's re-run gate).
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
    private const string OfficeEditAllowedFile = "ExternalAccessSwitches.cs";

    /// <summary>A setting L2 never writes, the token that spells it (any form: __, : or a constant), and its one allowed code file.</summary>
    public sealed record PersonSetSetting(string Name, string Pattern, string? AllowedSourceFile)
    {
        public Regex Token { get; } = new(Pattern, RegexOptions.CultureInvariant);

        public override string ToString() => Name;
    }

    private static readonly PersonSetSetting OfficeEdit =
        new("ExternalAccess__FlaggedOfficeEdit__Enabled", "(?i)FlaggedOfficeEdit", OfficeEditAllowedFile);

    private static readonly PersonSetSetting EmailFilingAlignment =
        new("EmailDocumentFilingAlignment__WritesEnabled", "(?i)EmailDocumentFilingAlignment(__|:)WritesEnabled", null);

    public static TheoryData<PersonSetSetting> PersonSetSettings => new() { OfficeEdit, EmailFilingAlignment };

    // ---- 1a. the H4b catalog ----------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(PersonSetSettings))]
    public void TheH4bCatalog_AndItsGeneratedOutputs_NeverWriteAPersonSetSetting(PersonSetSetting setting)
        => CatalogHits(CatalogFiles(), setting.Token).Should().BeEmpty(
            $"{setting.Name} is set by a person with the owner's go per environment, never by L2; H4b merges every catalog " +
            "entry on every run, so an entry would reset that go on the next L2 run");

    [Fact]
    public void CatalogRule_FiresOnAManifestEntryThatWritesEither()
    {
        CatalogHits([("manifest.yaml", "  - key: 'ExternalAccess__FlaggedOfficeEdit__Enabled'\n    per_env_source: 'literal'\n" +
                                       "    literal_value: 'true'\n")], OfficeEdit.Token).Should().ContainSingle("must-fire seed");
        CatalogHits([("Configure.generated.ps1", "    \"ExternalAccess:FlaggedOfficeEdit:Enabled=true\",")], OfficeEdit.Token)
            .Should().ContainSingle("must-fire seed (the ':' spelling)");
        CatalogHits([("manifest.yaml", "  - key: 'EmailDocumentFilingAlignment__WritesEnabled'\n    per_env_source: 'literal'\n" +
                                       "    literal_value: 'false'\n")], EmailFilingAlignment.Token).Should().ContainSingle("must-fire seed");
        CatalogHits([("Configure.generated.ps1", "    \"EmailDocumentFilingAlignment__WritesEnabled=false\",")], EmailFilingAlignment.Token)
            .Should().ContainSingle("must-fire seed (a generated line)");
    }

    [Fact]
    public void CatalogRule_DoesNotFireOnACommentLine_OrAnotherSetting()
    {
        CatalogHits([("manifest.yaml", "  #   - ExternalAccess__FlaggedOfficeEdit__Enabled — set by a person, never by L2\n" +
                                       "  #   - EmailDocumentFilingAlignment__WritesEnabled — set by a person, never by L2\n")], OfficeEdit.Token)
            .Should().BeEmpty("must-not-fire control: the manifest's own note");
        CatalogHits([("manifest.yaml", "  # EmailDocumentFilingAlignment__WritesEnabled is set by a person\n")], EmailFilingAlignment.Token)
            .Should().BeEmpty("must-not-fire control: a comment");
        const string other = "  - key: 'ExternalAccess__CustomerBusinessUnitId'\n  - key: 'EmailDocumentFilingAlignment__ManualMaxPerRun'\n";
        CatalogHits([("manifest.yaml", other)], OfficeEdit.Token).Should().BeEmpty("must-not-fire control: another setting");
        CatalogHits([("manifest.yaml", other)], EmailFilingAlignment.Token).Should().BeEmpty("must-not-fire control: another setting");
    }

    // ---- 1b. L2 production source -----------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(PersonSetSettings))]
    public void NoL2ProductionCode_NamesAPersonSetSetting_OutsideItsAllowedFile(PersonSetSetting setting)
    {
        var files = L2ProductionSourceFiles().Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
        files.Should().Contain(f => f.Item1 == OfficeEditAllowedFile, "the scan must see the L2 source");

        SourceHits(files, setting).Should().BeEmpty(
            $"{setting.Name} is set by a person, never by L2" +
            (setting.AllowedSourceFile is null ? string.Empty : $" (only {setting.AllowedSourceFile} names it, read-only)"));
    }

    [Theory]
    [InlineData("settings[\"ExternalAccess__FlaggedOfficeEdit__Enabled\"] = \"true\";")]
    [InlineData("var names = new[] { ExternalAccessSwitches.FlaggedOfficeEditNeverWritten };")]
    [InlineData("    [\"ExternalAccess:FlaggedOfficeEdit:Enabled\"] = bool.TrueString,")]
    public void SourceRule_FiresOnCodeNamingTheOfficeEditSetting_InAnotherFile(string seed)
        => SourceHits([("H4bBulkAppSettingsHandler.cs", seed)], OfficeEdit).Should().ContainSingle("must-fire seed: {0}", seed);

    [Theory]
    [InlineData("settings[\"EmailDocumentFilingAlignment__WritesEnabled\"] = \"false\";")]
    [InlineData("const string Key = \"EmailDocumentFilingAlignment:WritesEnabled\";")]
    public void SourceRule_FiresOnCodeNamingTheEmailFilingSetting_InAnyFile(string seed)
    {
        SourceHits([("H4bBulkAppSettingsHandler.cs", seed)], EmailFilingAlignment).Should().ContainSingle("must-fire seed: {0}", seed);
        SourceHits([(OfficeEditAllowedFile, seed)], EmailFilingAlignment).Should().ContainSingle("it has no allowed file: {0}", seed);
    }

    [Theory]
    [InlineData("// ExternalAccess__FlaggedOfficeEdit__Enabled is never written by L2 (held until #3861).")]
    [InlineData("/// <summary>Never writes ExternalAccess__FlaggedOfficeEdit__Enabled or EmailDocumentFilingAlignment__WritesEnabled.</summary>")]
    [InlineData("var placement = ExternalAccessSwitches.FlaggedUserPlacementWrites;")]
    [InlineData("var max = \"EmailDocumentFilingAlignment__ManualMaxPerRun\";")]
    public void SourceRule_DoesNotFireOnAComment_OrAnotherSetting(string control)
    {
        SourceHits([("H4bBulkAppSettingsHandler.cs", control)], OfficeEdit).Should().BeEmpty("must-not-fire control: {0}", control);
        SourceHits([("H4bBulkAppSettingsHandler.cs", control)], EmailFilingAlignment).Should().BeEmpty("must-not-fire control: {0}", control);
    }

    [Fact]
    public void SourceRule_DoesNotFireInTheOfficeEditConstantsFile()
        => SourceHits([(OfficeEditAllowedFile, "public const string X = \"ExternalAccess__FlaggedOfficeEdit__Enabled\";")], OfficeEdit)
            .Should().BeEmpty("must-not-fire control: the read-only constant");

    // ---- 2. the switch set ------------------------------------------------------------------------------------------

    [Fact]
    public void H11bWritesExactlyTheThreeSwitches_AndNeverAPersonSetSetting()
    {
        ExternalAccessSwitches.WrittenByL2.Should().BeEquivalentTo(
            "ExternalAccess__ExternalTeamShare__WritesEnabled",
            "ExternalAccess__ExternalTeamShare__ReownWritesEnabled",
            "ExternalAccess__FlaggedUserPlacement__WritesEnabled");
        ExternalAccessSwitches.WrittenByL2.Should().OnlyHaveUniqueItems();
        ExternalAccessSwitches.WrittenByL2.Should().NotContain(OfficeEdit.Name).And.NotContain(EmailFilingAlignment.Name);
        ExternalAccessSwitches.FlaggedOfficeEditNeverWritten.Should().Be(OfficeEdit.Name);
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

    /// <summary>Lines naming <paramref name="token"/> that are not comment lines (<c>#</c> in YAML / PowerShell, <c>//</c> in Bicep).</summary>
    private static List<string> CatalogHits(IEnumerable<(string Name, string Text)> files, Regex token)
        => files.SelectMany(f => f.Text.Split('\n').Select((line, i) => (f.Name, line, i)))
            .Where(x => !IsComment(x.line, "#") && !IsComment(x.line, "//") && token.IsMatch(x.line))
            .Select(x => $"{x.Name}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

    private static List<string> SourceHits(IEnumerable<(string Name, string Text)> files, PersonSetSetting setting)
        => files.Where(f => !string.Equals(f.Name, setting.AllowedSourceFile, StringComparison.Ordinal))
            .SelectMany(f => f.Text.Split('\n').Select((line, i) => (f.Name, line, i)))
            .Where(x => !IsComment(x.line, "//") && setting.Token.IsMatch(x.line))
            .Select(x => $"{x.Name}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

    private static bool IsComment(string line, string marker) => line.TrimStart().StartsWith(marker, StringComparison.Ordinal);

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
