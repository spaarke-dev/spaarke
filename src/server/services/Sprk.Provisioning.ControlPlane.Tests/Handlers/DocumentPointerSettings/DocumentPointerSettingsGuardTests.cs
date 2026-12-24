// -----------------------------------------------------------------------------
// DocumentPointerSettingsGuardTests.cs
//
// #4203 item 2 — pins:
//   1. Only DocumentPointerSettingNames.cs names either setting in L2 code, and neither the H4b catalog nor the stamp
//      templates name one; and only H9b's folder uses that file's constants. A second writer could reset or remove a
//      setting on a later run.
//   2. The one value L2 has for them is "true" (H9b's own tests fail on any other value or a removal on every path).
//   3. The column names are the BFF's (Spaarke.Dataverse.DocumentPointerBinding, which L2 does not reference).
// Each scan has a must-fire seed and a must-not-fire control.
// -----------------------------------------------------------------------------

using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.DocumentPointerSettings;

public sealed class DocumentPointerSettingsGuardTests
{
    private const string StepFolder = "/Handlers/DocumentPointerSettings/";
    private const string AllowedFile = StepFolder + "DocumentPointerSettingNames.cs";

    private static readonly Regex Token =
        new("(?i)ItemIdBoundBackfillComplete|StrictDerivedContainer", RegexOptions.CultureInvariant);

    /// <summary>The constants' class: a file has to name it to use them, also through an alias or a static using.</summary>
    private static readonly Regex Constants = new(@"\bDocumentPointerSettingNames\b", RegexOptions.CultureInvariant);

    [Fact]
    public void OnlyTheNamesFile_NamesEitherSetting()
    {
        var files = SourceFiles();
        files.Should().Contain(f => f.Name.EndsWith(AllowedFile, StringComparison.Ordinal), "the scan must see the L2 source");
        files.Should().Contain(f => f.Name.EndsWith("/manifest.yaml", StringComparison.Ordinal), "the scan must see the H4b catalog");
        files.Should().Contain(f => f.Name.EndsWith("/customer.bicep", StringComparison.Ordinal), "the scan must see the stamp templates");
        Hits(files).Should().BeEmpty("only H9b writes these settings, and only behind its checks");
    }

    [Theory]
    [InlineData("H4bBulkAppSettingsHandler.cs", "settings[\"DocumentPointer__StrictDerivedContainer\"] = \"false\";", 1)]
    [InlineData("manifest.yaml", "  - key: 'DocumentPointer__ItemIdBoundBackfillComplete'", 1)]
    [InlineData("customer.bicep", "  'DocumentPointer__StrictDerivedContainer': 'true'", 1)]
    [InlineData("H9BffDeployHandler.cs", "// DocumentPointer__StrictDerivedContainer is H9b's", 0)]
    [InlineData("manifest.yaml", "  # DocumentPointer__StrictDerivedContainer is H9b's", 0)]
    [InlineData(AllowedFile, "public const string X = \"DocumentPointer__StrictDerivedContainer\";", 0)]
    [InlineData("H9BffDeployHandler.cs", "settings[DocumentPointerSettingNames.StrictContainer] = \"false\";", 1)]
    [InlineData("H9BffDeployHandler.cs", "using Names = Sprk.X.DocumentPointerSettings.DocumentPointerSettingNames;", 1)]
    [InlineData("H9BffDeployHandler.cs", "// see DocumentPointerSettingNames", 0)]
    [InlineData(StepFolder + "H9bDocumentPointerSettingsHandler.cs", "using Names = X.DocumentPointerSettingNames;", 0)]
    [InlineData(StepFolder + "H9bDocumentPointerSettingsHandler.cs", "x[\"DocumentPointer__StrictDerivedContainer\"]", 1)]
    [InlineData("H9BffDeployHandler.cs", "var x = \"DocumentIntelligence__Enabled\";", 0)]
    public void TheScan_FiresOnASecondWriter_AndNotOnAComment(string file, string line, int hits)
        => Hits([(file, line)]).Should().HaveCount(hits);

    [Fact]
    public void TheOnlyValueIsTrue_AndTheSettingsAreWrittenBackfillFirst()
    {
        DocumentPointerSettingNames.OnValue.Should().Be("true");
        DocumentPointerSettingNames.All.Should().Equal(
            "DocumentPointer__ItemIdBoundBackfillComplete", "DocumentPointer__StrictDerivedContainer");
    }

    [Theory]
    [InlineData(null, DocumentPointerSettingState.Absent)]
    [InlineData("true", DocumentPointerSettingState.On)]
    [InlineData(" True ", DocumentPointerSettingState.On)]
    [InlineData("false", DocumentPointerSettingState.SetNotTrue)]
    [InlineData("", DocumentPointerSettingState.SetNotTrue)]
    [InlineData("1", DocumentPointerSettingState.SetNotTrue)]
    public void StateOf_ReadsAsTheBffBindsIt(string? value, DocumentPointerSettingState state)
        => DocumentPointerSettingNames.StateOf(value).Should().Be(state);

    [Fact]
    public void TheOwedCommand_GivesEveryParameterTheScriptRequires()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "Invoke-DocumentContainerMigration.ps1"));
        var required = Regex.Matches(script, @"\[Parameter\(Mandatory\)\]\s*\[string\]\s*\$(\w+)").Select(m => m.Groups[1].Value).ToList();
        required.Should().Contain("BffBaseUrl", "the scan must see the script's parameters");
        foreach (var name in required)
        {
            DocumentPointerSettingsGates.StrictOwedNext.Should().Contain($"-{name} <".Replace("-ApiScope <", "-ApiScope api://<", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void TheColumnsAreTheBffs()
    {
        var binding = File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "shared", "Spaarke.Dataverse", "DocumentPointerBinding.cs"));
        binding.Should().Contain($"ItemIdColumn = \"{DocumentPointerColumns.ItemId}\";");
        binding.Should().Contain($"BoundItemIdColumn = \"{DocumentPointerColumns.BoundItemId}\";");
    }

    private static List<string> Hits(IEnumerable<(string Name, string Text)> files)
        => files.SelectMany(f => f.Text.Split('\n').Select(line => (f.Name, Line: line.TrimStart())))
            .Where(x => !x.Line.StartsWith("//", StringComparison.Ordinal) && !x.Line.StartsWith('#') && IsHit(x.Name, x.Line))
            .Select(x => $"{x.Name}: {x.Line.Trim()}")
            .ToList();

    private static bool IsHit(string file, string line)
        => (Token.IsMatch(line) && !file.EndsWith(AllowedFile, StringComparison.Ordinal))
           || (Constants.IsMatch(line) && !file.Contains(StepFolder, StringComparison.Ordinal));

    /// <summary>Every scanned file by its path with forward slashes.</summary>
    private static List<(string Name, string Text)> SourceFiles()
    {
        var root = RepoRoot();
        var sep = Path.DirectorySeparatorChar;
        var source = Directory.EnumerateDirectories(Path.Combine(root, "src", "server", "services"), "Sprk.Provisioning.ControlPlane*")
            .Where(d => !d.EndsWith(".Tests", StringComparison.Ordinal))
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal));
        var catalog = Directory.EnumerateFiles(Path.Combine(root, "scripts", "canonical-secret-catalog"), "*", SearchOption.AllDirectories);
        var templates = Directory.EnumerateFiles(Path.Combine(root, "infrastructure", "bicep"), "*.bicep", SearchOption.AllDirectories);
        return source.Concat(catalog).Concat(templates).Select(f => (f.Replace(sep, '/'), File.ReadAllText(f))).ToList();
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) { return dir.FullName; }
        }
        throw new InvalidOperationException("Could not locate the repo root.");
    }
}
