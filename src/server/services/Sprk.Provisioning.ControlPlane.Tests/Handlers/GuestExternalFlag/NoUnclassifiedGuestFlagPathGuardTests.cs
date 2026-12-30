// -----------------------------------------------------------------------------
// NoUnclassifiedGuestFlagPathGuardTests.cs
//
// P2 B (H11b) — source-scan guards over the L2 projects (src/server/services/Sprk.Provisioning.ControlPlane.*):
//
//   1. No path that flags guests as external without classifying them. The script this step ports has such a mode; L2
//      must not: a guest is flagged only when its home directory resolves and is not a customer directory. Any name,
//      switch or comment that spells an "all guests are external" path fails the build.
//   2. One writer of the flag. The column name as a Web API token (the bare literal, an escaped JSON key, or an OData
//      filter on it) appears only in H11b's Dataverse store, so a second, unclassified writer cannot appear quietly.
//      Prose that merely mentions the column (diagnostics, comments) is not a token and is allowed.
//
// Each rule has a must-fire seed and a must-not-fire control.
// -----------------------------------------------------------------------------

using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.GuestExternalFlag;

public sealed class NoUnclassifiedGuestFlagPathGuardTests
{
    private const string GuardFileName = "NoUnclassifiedGuestFlagPathGuardTests.cs";
    private const string StoreFileName = "DataverseWebApiGuestSystemUserStore.cs";

    private static readonly Regex[] UnclassifiedPath =
    [
        // No word boundaries: identifiers glue the words together (SetAllGuestsAsync, markExternalForAllGuests).
        new(@"(?i)(all|every)[\W_]*guests?[\W_]*(are[\W_]*)?(flagged[\W_]*)?(as[\W_]*)?external", RegexOptions.CultureInvariant),
        new(@"(?i)(set|flag|mark)[\W_]*(all|every)[\W_]*guests?", RegexOptions.CultureInvariant),
        new(@"(?i)external[\W_]*(for[\W_]*)?(all|every)[\W_]*guests?", RegexOptions.CultureInvariant),
    ];

    // The column as a Web API token: "sprk_isexternal" as a whole C# literal, \"sprk_isexternal\" inside a JSON string,
    // or an OData comparison on it.
    private static readonly Regex FlagToken = new(
        @"""sprk_isexternal""|\\""sprk_isexternal\\""|\bsprk_isexternal\s+(eq|ne)\b",
        RegexOptions.CultureInvariant);

    [Fact]
    public void NoL2Source_SpellsAnUnclassifiedAllGuestsExternalPath()
    {
        var offenders = L2SourceFiles(includeTests: true)
            .Where(f => !string.Equals(Path.GetFileName(f), GuardFileName, StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, line, i)))
            .Where(x => UnclassifiedPath.Any(r => r.IsMatch(x.line)))
            .Select(x => $"{Path.GetRelativePath(RepoRoot(), x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        offenders.Should().BeEmpty(
            "a guest is flagged external only when its home directory resolves and is not a customer directory; there is no " +
            "unclassified mode (P2 B)");
    }

    [Theory]
    [InlineData("public bool AllGuestsExternal { get; set; }")]
    [InlineData("[switch]$AllGuestsAreExternal")]
    [InlineData("// treat every guest as external")]
    [InlineData("if (options.AllGuestsFlaggedAsExternal) { }")]
    [InlineData("private Task SetAllGuestsAsync() => Task.CompletedTask;")]
    [InlineData("var markExternalForAllGuests = true;")]
    [InlineData("// flag every guest")]
    public void UnclassifiedPathRule_FiresOnTheSeed(string seed)
        => UnclassifiedPath.Any(r => r.IsMatch(seed)).Should().BeTrue("must-fire seed: {0}", seed);

    [Theory]
    [InlineData("// an outsider guest keeps a blank flag until the pass writes it")]
    [InlineData("\"H11b refuses rather than treat every guest as foreign.\"")]
    [InlineData("var guests = h11Guests.Where(g => g.Kind == ProvisionedUserKind.B2BGuest).ToList();")]
    [InlineData("// all guests H11 invited are classified")]
    [InlineData("GuestAction.SetExternal")]
    public void UnclassifiedPathRule_DoesNotFireOnTheControl(string control)
        => UnclassifiedPath.Any(r => r.IsMatch(control)).Should().BeFalse("must-not-fire control: {0}", control);

    [Fact]
    public void TheFlagColumnToken_AppearsOnlyInH11bsStore()
    {
        var holders = L2SourceFiles(includeTests: false)
            .Where(f => FlagToken.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();

        holders.Should().Equal([StoreFileName],
            "the flag is written by one classified path only; a second writer must go through H11b's rules");
    }

    [Theory]
    [InlineData("internal const string ExternalColumn = \"sprk_isexternal\";")]
    [InlineData("var body = \"{\\\"sprk_isexternal\\\":true}\";")]
    [InlineData("var filter = \"$filter=sprk_isexternal eq true\";")]
    public void FlagTokenRule_FiresOnTheSeed(string seed)
        => FlagToken.IsMatch(seed).Should().BeTrue("must-fire seed: {0}", seed);

    [Theory]
    [InlineData("\"A flagged user must never write a systemuser row (it could clear sprk_isexternal).\"")]
    [InlineData("/// <summary>Write <c>sprk_isexternal = true</c>.</summary>")]
    [InlineData("[JsonPropertyName(ExternalColumn)]")]
    public void FlagTokenRule_DoesNotFireOnTheControl(string control)
        => FlagToken.IsMatch(control).Should().BeFalse("must-not-fire control: {0}", control);

    private static IEnumerable<string> L2SourceFiles(bool includeTests)
    {
        var services = Path.Combine(RepoRoot(), "src", "server", "services");
        var projects = Directory.EnumerateDirectories(services, "Sprk.Provisioning.ControlPlane*", SearchOption.TopDirectoryOnly)
            .Where(d => includeTests || !d.EndsWith(".Tests", StringComparison.Ordinal))
            .ToList();
        projects.Should().HaveCountGreaterThanOrEqualTo(includeTests ? 4 : 3, "the scan must see the L2 projects");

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
