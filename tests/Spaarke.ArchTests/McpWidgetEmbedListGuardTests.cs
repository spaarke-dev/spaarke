using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #3550 (spaarkeai-mcp-bff-api-r2, found at the 049 dev deploy): <c>scripts/Deploy-BffApi.ps1</c> built all five MCP App widgets but
/// checked that only three were embedded, because tasks 037c and 040 added widgets to the csproj and the CI workflow and missed the
/// script's lists. A widget whose build failed would then ship as a BFF answering <c>resources/read</c> with an error.
/// This guard keeps the three lists that name the embedded widgets identical:
/// <list type="bullet">
///   <item>the <c>Sprk.Bff.Api.Widgets.&lt;name&gt;.html</c> logical names in <c>Sprk.Bff.Api.csproj</c> (what is embedded);</item>
///   <item><c>$McpWidgetNames</c> in <c>scripts/Deploy-BffApi.ps1</c> (what a local deploy builds and checks);</item>
///   <item>the <c>Sprk.Bff.Api.Widgets.&lt;name&gt;.html</c> checks in <c>.github/workflows/publish-bff-artifact.yml</c> (what CI checks).</item>
/// </list>
/// Enforced by: this test (ArchTests run in the Stop hook and CI). Must-fire and must-not-fire controls below.
/// </summary>
public sealed class McpWidgetEmbedListGuardTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private const string Csproj = "src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj";
    private const string DeployScript = "scripts/Deploy-BffApi.ps1";
    private const string PublishWorkflow = ".github/workflows/publish-bff-artifact.yml";

    private static readonly Regex LogicalName = new(@"Sprk\.Bff\.Api\.Widgets\.([a-z0-9-]+)\.html", RegexOptions.Compiled);
    private static readonly Regex ScriptList = new(@"^\s*\$McpWidgetNames\s*=\s*@\(([^)]*)\)", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex QuotedName = new(@"""([a-z0-9-]+)""", RegexOptions.Compiled);

    /// <summary>The widget names a csproj or workflow text names as <c>Sprk.Bff.Api.Widgets.&lt;name&gt;.html</c>.</summary>
    internal static SortedSet<string> NamesIn(string text) =>
        new(LogicalName.Matches(text).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

    /// <summary>The names in the deploy script's ONE <c>$McpWidgetNames = @(...)</c> list; null when the script has no such list.</summary>
    internal static SortedSet<string>? ScriptNamesIn(string script)
    {
        var list = ScriptList.Matches(script);
        if (list.Count != 1)
        {
            return null;
        }

        return new SortedSet<string>(QuotedName.Matches(list[0].Groups[1].Value).Select(m => m.Groups[1].Value), StringComparer.Ordinal);
    }

    /// <summary>The differences between the three lists, one line each; empty when they agree.</summary>
    internal static List<string> Differences(string csproj, string script, string workflow)
    {
        var embedded = NamesIn(csproj);
        var problems = new List<string>();
        if (embedded.Count == 0)
        {
            problems.Add($"{Csproj} embeds no Sprk.Bff.Api.Widgets.<name>.html resource; the guard cannot find the widget list");
            return problems;
        }

        var scripted = ScriptNamesIn(script);
        if (scripted is null)
        {
            problems.Add($"{DeployScript} must define the widget list exactly once as $McpWidgetNames = @(\"...\", ...)");
        }
        else
        {
            problems.AddRange(embedded.Except(scripted).Select(n => $"{DeployScript} $McpWidgetNames is missing '{n}' (embedded by {Csproj})"));
            problems.AddRange(scripted.Except(embedded).Select(n => $"{DeployScript} $McpWidgetNames names '{n}', which {Csproj} does not embed"));
        }

        var checkedInCi = NamesIn(workflow);
        problems.AddRange(embedded.Except(checkedInCi).Select(n => $"{PublishWorkflow} does not check that '{n}' is embedded"));
        problems.AddRange(checkedInCi.Except(embedded).Select(n => $"{PublishWorkflow} checks '{n}', which {Csproj} does not embed"));
        return problems;
    }

    [Fact(DisplayName = "The deploy script, the CI publish workflow and the csproj name the same MCP widgets (#3550)")]
    public void EmbeddedWidgetLists_Agree()
    {
        var problems = Differences(Read(Csproj), Read(DeployScript), Read(PublishWorkflow));
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private const string FixtureCsproj =
        "<EmbeddedResource LogicalName=\"Sprk.Bff.Api.Widgets.decisions.html\" />\n<EmbeddedResource LogicalName=\"Sprk.Bff.Api.Widgets.email-compose.html\" />";

    private const string FixtureWorkflow =
        "grep -aq \"Sprk.Bff.Api.Widgets.decisions.html\"\ngrep -aq \"Sprk.Bff.Api.Widgets.email-compose.html\"";

    [Fact(DisplayName = "Must not fire: lists that agree give no difference")]
    public void Agreeing_Lists_PassTheGuard()
    {
        Assert.Empty(Differences(FixtureCsproj, "$McpWidgetNames = @(\"decisions\", \"email-compose\")", FixtureWorkflow));
    }

    [Fact(DisplayName = "MUST FIRE: the deploy script misses an embedded widget (the #3550 defect)")]
    public void Script_MissingAWidget_Fires()
    {
        var problems = Differences(FixtureCsproj, "$McpWidgetNames = @(\"decisions\")", FixtureWorkflow);
        Assert.Contains(problems, p => p.Contains("missing 'email-compose'", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "MUST FIRE: the deploy script has no single widget list (hard-coded lists again)")]
    public void Script_WithoutTheList_Fires()
    {
        var problems = Differences(FixtureCsproj, "foreach ($w in @(\"decisions\", \"email-compose\")) {}", FixtureWorkflow);
        Assert.Contains(problems, p => p.Contains("exactly once", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "MUST FIRE: the CI workflow does not check an embedded widget")]
    public void Workflow_MissingAWidget_Fires()
    {
        var problems = Differences(FixtureCsproj, "$McpWidgetNames = @(\"decisions\", \"email-compose\")", "grep -aq \"Sprk.Bff.Api.Widgets.decisions.html\"");
        Assert.Contains(problems, p => p.Contains("does not check that 'email-compose'", StringComparison.Ordinal));
    }

    private static string Read(string relativePath) => File.ReadAllText(Path.Combine(RepoRoot, relativePath));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
               ?? throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}
