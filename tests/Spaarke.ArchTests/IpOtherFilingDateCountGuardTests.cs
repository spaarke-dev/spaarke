using System.Text.RegularExpressions;
using Spaarke.Dataverse.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: <c>scripts/Set-IpFieldSecurity.ps1 -Target IpRightTypeAndParent</c> counts the rights that hold another filing date than the
/// right it comes from. Which routes take their date from a parent, and from a parent of which filing types, is <see cref="IpInternationalFilingDate"/>'s
/// to say; the engine's table (<c>$FilingDateFrom</c>) says the same.
/// </summary>
/// <remarks>Enforced by: this scan (CI and the Stop hook). Must fire: a route or a filing type left out, one too many. The real script is the must-not-fire
/// control.</remarks>
public class IpOtherFilingDateCountGuardTests
{
    private static string Engine() => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "Set-DocumentPointerFieldSecurity.ps1"));

    /// <summary>What is different between the engine's table and the rule, a line per route.</summary>
    internal static IReadOnlyList<string> Problems(string engine)
    {
        var table = Regex.Match(engine, @"^\$FilingDateFrom = @\{(?<b>.*?)^\}", RegexOptions.Multiline | RegexOptions.Singleline).Groups["b"].Value;
        var found = Regex.Matches(table, @"'(?<r>\d+)' = @\((?<c>[^)]*)\)").ToDictionary(m => long.Parse(m.Groups["r"].Value),
            m => string.Join(", ", Regex.Matches(m.Groups["c"].Value, "'([^']+)'").Select(c => c.Groups[1].Value).Order(StringComparer.Ordinal)));
        string? Wanted(long route) => IpInternationalFilingDate.OriginOf(route) switch
        {
            IpFilingDateOrigin.PctApplication => IpInternationalFilingDate.PctApplicationCode,
            IpFilingDateOrigin.EuropeanPatent => string.Join(", ", IpInternationalFilingDate.EuropeanPatentCodes.Order(StringComparer.Ordinal)),
            _ => null,
        };
        return IpInternationalFilingDate.Routes.Concat(found.Keys).Distinct().Order()
            .Where(route => Wanted(route) != found.GetValueOrDefault(route))
            .Select(route => $"{route}: [{found.GetValueOrDefault(route)}], expected [{Wanted(route)}]").ToList();
    }

    [Fact(DisplayName = "IP filing date count: the script compares the routes and the parents that the filing date rule names")]
    public void TheScriptComparesWhatTheRuleNames()
    {
        var problems = Problems(Engine());
        Assert.True(problems.Count == 0, "scripts/Set-DocumentPointerFieldSecurity.ps1 ($FilingDateFrom) and IpInternationalFilingDate disagree:\n  " + string.Join("\n  ", problems));
    }

    [Theory(DisplayName = "IP filing date count controls (must fire): a route or a filing type left out, and one too many")]
    [InlineData("'659490004' = @('WO-PAT-PCT')", "", "659490004: [], expected [WO-PAT-PCT]")]
    [InlineData("'659490005' = @('EP-PAT-APP', 'EP-PAT-DIV', 'EP-PAT-EPCT')", "'659490005' = @('EP-PAT-APP', 'EP-PAT-DIV')", "659490005: [EP-PAT-APP, EP-PAT-DIV], expected")]
    [InlineData("'659490002' = @('WO-PAT-PCT')", "'659490002' = @('WO-PAT-PCT'); '659490001' = @('WO-PAT-PCT')", "659490001: [WO-PAT-PCT], expected []")]
    public void ADifference_Fires(string real, string changed, string expected)
    {
        var engine = Engine();
        Assert.Contains(real, engine);
        Assert.StartsWith(expected, Assert.Single(Problems(engine.Replace(real, changed, StringComparison.Ordinal))), StringComparison.Ordinal);
    }
}
