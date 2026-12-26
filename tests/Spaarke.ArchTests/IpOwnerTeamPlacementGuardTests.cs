using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 046, IP owner team business-unit placement. <c>scripts/Set-IpPartySchema.ps1</c> places the owner team
/// "Spaarke IP Users" and gives it the IP User role. This guard reads the script and requires that
/// <list type="number">
/// <item>the placement assertion (<c>Assert-IpOwnerTeamPlacement</c>, scripts/common/IpOwnerTeamPlacement.ps1) runs in <c>Sync-IpTeam</c> before the
/// team is created or moved and before the role is added, and the role is added only inside the branch the assertion guards;</item>
/// <item><c>Sync-IpTeam</c> never takes the root business unit as the team's unit (<c>Get-RootBusinessUnitId</c> is not called there);</item>
/// <item>the team's create and move bodies bind the resolved unit (<c>$targetBu</c>) only.</item>
/// </list>
/// The decision functions themselves are tested with a synthetic business-unit tree in <c>tests/scripts/IpOwnerTeamPlacement.Tests.ps1</c>.
/// Enforced by: this guard (Stop hook and CI), with must-fire and must-not-fire controls over source text.
/// </summary>
public class IpOwnerTeamPlacementGuardTests
{
    private static string ScriptPath => Path.Combine(SourceScan.RepoRoot, "scripts", "Set-IpPartySchema.ps1");
    private static string HelperPath => Path.Combine(SourceScan.RepoRoot, "scripts", "common", "IpOwnerTeamPlacement.ps1");

    [Fact(DisplayName = "IP owner team business-unit placement: Set-IpPartySchema.ps1 asserts the placement before it creates, moves or gives a role to the team")]
    public void ScriptAssertsPlacementBeforeTeamWrites()
    {
        var violations = PlacementViolations(File.ReadAllText(ScriptPath));
        Assert.True(violations.Count == 0,
            "IP owner team business-unit placement (spaarke-ip-module-r1 task 046) is not enforced in scripts/Set-IpPartySchema.ps1:\n  " + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "IP owner team business-unit placement: the assertion helper exists, refuses with its own name, and the script loads it")]
    public void HelperDefinesTheAssertion()
    {
        var helper = File.ReadAllText(HelperPath);
        Assert.Contains("function Assert-IpOwnerTeamPlacement", helper, StringComparison.Ordinal);
        Assert.Contains("IP owner team business-unit placement refused", helper, StringComparison.Ordinal);
        Assert.Contains("common/IpOwnerTeamPlacement.ps1", File.ReadAllText(ScriptPath), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "IP owner team business-unit placement guard control: the real script is clean (must not fire); each breach is reported (must fire)")]
    public void GuardFiresOnEachBreach()
    {
        var real = File.ReadAllText(ScriptPath).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Empty(PlacementViolations(real)); // must not fire

        // Must fire: the assertion call is removed.
        Assert.Contains("Assert-IpOwnerTeamPlacement", Assert.Single(PlacementViolations(real.Replace("Assert-IpOwnerTeamPlacement -Units", "Write-Host -Units", StringComparison.Ordinal))), StringComparison.Ordinal);

        // Must fire: the team is created in the root business unit.
        var rootCreate = real.Replace("'businessunitid@odata.bind' = \"/businessunits($targetBu)\"; description", "'businessunitid@odata.bind' = \"/businessunits($rootBu)\"; description", StringComparison.Ordinal);
        Assert.NotEqual(real, rootCreate);
        Assert.NotEmpty(PlacementViolations(rootCreate));

        // Must fire: Sync-IpTeam asks for the root unit.
        var rootCall = real.Replace("$placement = Get-IpTeamPlacement\n    $res = $placement.Resolution\n    if ($res.Status -in", "$rootBu = Get-RootBusinessUnitId\n    $placement = Get-IpTeamPlacement\n    $res = $placement.Resolution\n    if ($res.Status -in", StringComparison.Ordinal);
        Assert.NotEqual(real, rootCall);
        Assert.Contains("Get-RootBusinessUnitId", Assert.Single(PlacementViolations(rootCall)), StringComparison.Ordinal);

        // Must fire: the role is added outside the branch the assertion guards (the guard flag is dropped).
        var ungated = real.Replace("if (-not $grantRole) {", "if ($false) {", StringComparison.Ordinal);
        Assert.NotEqual(real, ungated);
        Assert.NotEmpty(PlacementViolations(ungated));

        // Must fire: the function is gone.
        Assert.NotEmpty(PlacementViolations("function Other { }"));

        // Must not fire: formatting, comments and unrelated functions do not change the verdict.
        Assert.Empty(PlacementViolations("# header\n" + real + "\nfunction Later { $rootBu = Get-RootBusinessUnitId }\n"));
    }

    /// <summary>What <c>Sync-IpTeam</c> in the script text does wrongly with the team's business unit; empty when it is sound.</summary>
    internal static List<string> PlacementViolations(string script)
    {
        var body = FunctionBody(script, "Sync-IpTeam");
        if (body is null) return ["Sync-IpTeam is not found in the script"];

        var violations = new List<string>();
        var assertAt = body.IndexOf("Assert-IpOwnerTeamPlacement", StringComparison.Ordinal);
        var createAt = body.IndexOf("-Path 'teams' -Method POST", StringComparison.Ordinal);
        var moveAt = body.IndexOf("-Method PATCH", StringComparison.Ordinal);
        var roleAt = body.IndexOf("teamroles_association\" \"roles(", StringComparison.Ordinal);

        if (assertAt < 0) violations.Add("Sync-IpTeam does not call Assert-IpOwnerTeamPlacement");
        else
        {
            foreach (var (name, at) in new[] { ("creates the team", createAt), ("moves the team", moveAt), ("adds the role", roleAt) })
                if (at >= 0 && at < assertAt) violations.Add($"Sync-IpTeam {name} before it calls Assert-IpOwnerTeamPlacement");
        }

        if (body.Contains("Get-RootBusinessUnitId", StringComparison.Ordinal))
            violations.Add("Sync-IpTeam calls Get-RootBusinessUnitId: the team's unit is the resolved customer unit, never the root");
        if (Regex.IsMatch(body, @"businessunits\(\$rootBu\)", RegexOptions.CultureInvariant))
            violations.Add("Sync-IpTeam binds the team to $rootBu");
        foreach (Match m in Regex.Matches(body, @"'businessunitid@odata\.bind'\s*=\s*""/businessunits\((?<id>[^)]*)\)"""))
            if (m.Groups["id"].Value != "$targetBu")
                violations.Add($"Sync-IpTeam binds a business unit other than $targetBu: {m.Groups["id"].Value}");

        // The role goes in only in the branch that follows the grant flag the assertion sets up.
        if (roleAt >= 0)
        {
            var gate = body.IndexOf("if (-not $grantRole) {", StringComparison.Ordinal);
            if (gate < 0 || gate > roleAt) violations.Add("Sync-IpTeam adds the role without the $grantRole gate");
            if (!body.Contains("$grantRole = ($res.Status -eq 'Customer')", StringComparison.Ordinal))
                violations.Add("Sync-IpTeam does not derive $grantRole from the customer-unit resolution");
        }

        return violations;
    }

    /// <summary>The text of <c>function Name</c> up to its closing brace at column 0, or null.</summary>
    internal static string? FunctionBody(string script, string name)
    {
        var text = script.Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = text.IndexOf("function " + name, StringComparison.Ordinal);
        if (start < 0) return null;
        var end = text.IndexOf("\n}", start, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..(end + 2)];
    }
}
