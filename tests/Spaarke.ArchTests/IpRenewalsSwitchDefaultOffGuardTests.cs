using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405b (uac-r2 ruling 2026-12-22): no file in the repository turns the engine's renewal writes to IP on
/// (<c>Rules:IpRenewals:Enabled</c>, <see cref="IpRenewalsOptions"/>). Turning it on is uac-r2's per-environment settings change on the owner's
/// go, never a commit. Two scans:
/// <list type="bullet">
/// <item>every <c>appsettings*.json</c>, read by the framework's own JSON configuration provider and judged by the option's own
/// <see cref="IpRenewalsOptions.IsOn"/>, does not set it on (an explicit false is fine);</item>
/// <item>no deployment file (Bicep, scripts, pipelines, the environment registry, the app-settings catalog) names the section at all.</item>
/// </list>
/// Not covered: a setting assembled at run time from pieces, and a setting made by hand on an App Service.
/// Enforced by: this scan (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls. The compiled default is
/// <c>IpRenewalsSwitchTests</c>'s.
/// </summary>
public sealed class IpRenewalsSwitchDefaultOffGuardTests
{
    private static readonly Regex Section = new(@"Rules(:|__)IpRenewals(?![A-Za-z0-9])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DeployToken = new(@"#\{[^}]*\}#", RegexOptions.Compiled);

    private static readonly (string Root, string[] Patterns)[] DeploymentFiles =
    [
        ("scripts", ["*.ps1", "*.psm1", "*.json", "*.yml", "*.yaml", "*.sh", "*.py"]),
        ("infrastructure", ["*.bicep", "*.bicepparam", "*.json", "*.ps1"]),
        ("config", ["*.json"]),
        (".github", ["*.yml", "*.yaml"]),
    ];

    [Fact(DisplayName = "405b switch: no appsettings file in the repository turns Rules:IpRenewals:Enabled on")]
    public void NoAppSettingsFileTurnsItOn()
    {
        var files = new[] { "src", "tests", "config" }.SelectMany(root => Files(root, "appsettings*.json")).ToList();

        Assert.Contains(files, f => f.EndsWith("appsettings.template.json", StringComparison.Ordinal)); // the scan sees the BFF's own
        var on = files.Where(f => TurnsItOn(File.ReadAllText(f))).Select(Rel).ToList();
        Assert.True(on.Count == 0, "These files turn the engine's renewal writes to IP on; that is a per-environment settings change, never a commit:\n  "
                                   + string.Join("\n  ", on));
    }

    [Fact(DisplayName = "405b switch: no deployment file names Rules:IpRenewals")]
    public void NoDeploymentFileNamesIt()
    {
        var files = DeploymentFiles.SelectMany(s => s.Patterns.SelectMany(p => Files(s.Root, p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        Assert.True(files.Count > 50, $"the scan must see the deployment files (found {files.Count})");
        var named = files.Where(f => Section.IsMatch(File.ReadAllText(f))).Select(Rel).ToList();
        Assert.True(named.Count == 0, "These deployment files name Rules:IpRenewals; turning the renewal writes on is uac-r2's settings change on the owner's go:\n  "
                                      + string.Join("\n  ", named));
    }

    [Theory(DisplayName = "405b switch controls: a nested, flat, string or deploy-token true in appsettings fires; false, absent and another section do not")]
    [InlineData("""{ "Rules": { "IpRenewals": { "Enabled": true } } }""", true)]
    [InlineData("""{ "Rules": { "IpRenewals": { "Enabled": "True" } } }""", true)]
    [InlineData("""{ "Rules:IpRenewals:Enabled": "true" }""", true)]
    [InlineData("""{ /* note */ "rules": { "iprenewals": { "enabled": true } } }""", true)]
    [InlineData("""{ "Rules": { "IpRenewals": { "Enabled": #{RENEWALS}# } } }""", true)]
    [InlineData("""{ "Rules": { "IpRenewals": { "Enabled": "#{RENEWALS}#" } } }""", true)]
    [InlineData("""{ "Other": { "Port": #{PORT}# }, "Rules": { "IpRenewals": { "Enabled": false } } }""", false)]
    [InlineData("""{ "Rules": { "IpRenewals": { "Enabled": false } } }""", false)]
    [InlineData("""{ "Rules": { "MissSweep": { "Enabled": true } } }""", false)]
    [InlineData("{ }", false)]
    public void AppSettingsScan_MustFireAndMustNotFire(string json, bool fires) => Assert.Equal(fires, TurnsItOn(json));

    [Theory(DisplayName = "405b switch controls: the environment-variable and colon forms of the section fire in a deployment file; another section does not")]
    [InlineData("Rules__IpRenewals__Enabled=true", true)]
    [InlineData("{ name: 'Rules:IpRenewals:Enabled', value: 'true' }", true)]
    [InlineData("Rules__MissSweep__Enabled=true", false)]
    public void DeploymentScan_MustFireAndMustNotFire(string text, bool fires) => Assert.Equal(fires, Section.IsMatch(text));

    /// <summary>
    /// Whether an appsettings document turns the flag on, as the host would read it. A deploy-time <c>#{TOKEN}#</c> (the BFF template's, quoted or
    /// not) reads as <c>true</c>: what it becomes is not in the repository, so the flag may not be one.
    /// </summary>
    private static bool TurnsItOn(string json) =>
        IpRenewalsOptions.IsOn(new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(DeployToken.Replace(json, "true")))).Build()[IpRenewalsOptions.EnabledKey]);

    private static IEnumerable<string> Files(string root, string pattern)
    {
        var path = Path.Combine(RepoRoot, root);
        string[] skipped = ["bin", "obj", "node_modules"];
        return Directory.Exists(path)
            ? Directory.EnumerateFiles(path, pattern, SearchOption.AllDirectories).Where(f => !Rel(f).Split('/').Any(skipped.Contains))
            : [];
    }

    private static string Rel(string path) => Path.GetRelativePath(RepoRoot, path).Replace('\\', '/');

    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "server", "api")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
