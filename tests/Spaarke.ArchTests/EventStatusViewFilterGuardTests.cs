using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #1709 (D-28): <c>statuscode</c> is the authoritative status of a <c>sprk_event</c>; <c>sprk_eventstatus</c> is deprecated and is
/// null or stale on most rows. No Dataverse view, chart definition or grid-configuration seed in the repo may filter on it, or
/// show it as the status column: those lists then miss open tasks. The "open" views keep their old meaning (Open only):
/// <c>statuscode eq 659490001</c>. Widening them to <c>EventStatusCode.IsOpenWork</c> is a separate product decision.
/// </summary>
/// <remarks>
/// <para>Scope: every savedquery XML under <c>src/dataverse/solutions/**/SavedQueries</c>, every JSON under
/// <c>infrastructure/dataverse</c> (chart definitions) and every JSON under <c>scripts/seed-data</c> (grid configurations).
/// Deliberately NOT scanned: <c>Entity.xml</c> (the column's definition) and the forms (the column's placement on the Event modal
/// form), which stay until the owner approves removal of the column. <c>EventStatusDeprecationTests</c> in the BFF tests already
/// scans <c>src</c> and <c>scripts</c> but skips the solution export; this guard covers that export and <c>infrastructure</c>.</para>
/// <para>Enforced by: this source scan (CI and the Stop hook). Must-fire: the pre-fix view filter, layout cell and chart FetchXML.
/// Must-not-fire: the statuscode forms of each, and an unrelated column whose name merely contains "status".</para>
/// </remarks>
public class EventStatusViewFilterGuardTests
{
    private const string Deprecated = "sprk_eventstatus";

    internal static bool ReferencesDeprecatedColumn(string content) =>
        content.Contains(Deprecated, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void NoSolutionView_ChartDefinition_Or_GridConfigSeed_UsesTheDeprecatedEventStatusColumn()
    {
        var root = SourceScan.RepoRoot;
        var views = Directory.EnumerateFiles(Path.Combine(root, "src", "dataverse", "solutions"), "*.xml", SearchOption.AllDirectories)
            .Where(f => f.Replace('\\', '/').Contains("/SavedQueries/", StringComparison.Ordinal))
            .ToList();
        var eventViews = views.Count(f => f.Replace('\\', '/').Contains("/sprk_Event/SavedQueries/", StringComparison.Ordinal));
        var charts = Directory.EnumerateFiles(Path.Combine(root, "infrastructure", "dataverse"), "*.json", SearchOption.AllDirectories).ToList();
        var seeds = Directory.EnumerateFiles(Path.Combine(root, "scripts", "seed-data"), "*.json", SearchOption.AllDirectories).ToList();

        // A wrong path must not pass silently.
        Assert.True(eventViews >= 10, $"Expected the sprk_Event saved queries in the solution export, found {eventViews}.");
        Assert.NotEmpty(charts);
        Assert.NotEmpty(seeds);

        var offenders = views.Concat(charts).Concat(seeds)
            .Where(f => ReferencesDeprecatedColumn(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .ToList();

        Assert.True(offenders.Count == 0,
            "D-28 / #1709: these views, chart definitions or grid-config seeds still use sprk_eventstatus; use statuscode " +
            "(the open views use statuscode eq 659490001):\n" + string.Join("\n", offenders));
    }

    [Theory]
    // Must fire: the pre-fix text.
    [InlineData("<condition attribute=\"sprk_eventstatus\" operator=\"eq\" value=\"1\" />", true)]
    [InlineData("<cell name=\"sprk_eventstatus\" width=\"111\" />", true)]
    [InlineData("{\"sprk_fetchxmlquery\":\"<condition attribute=\\\"sprk_eventstatus\\\" operator=\\\"eq\\\" value=\\\"1\\\" />\"}", true)]
    [InlineData("\"allowlist\":[\"SPRK_EVENTSTATUS\"]", true)]
    // Must not fire: the corrected text, and other status-like columns.
    [InlineData("<condition attribute=\"statuscode\" operator=\"eq\" value=\"659490001\" />", false)]
    [InlineData("<cell name=\"statuscode\" width=\"111\" />", false)]
    [InlineData("<condition attribute=\"sprk_status\" operator=\"eq\" value=\"1\" />", false)]
    public void TheMatcher_FiresOnTheDeprecatedColumn_AndOnlyOnIt(string content, bool expected) =>
        Assert.Equal(expected, ReferencesDeprecatedColumn(content));
}
