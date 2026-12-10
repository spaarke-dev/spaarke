using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4 slice B (uac-r2 option 1, 2026-12-09): the ontology writer role (<c>Spaarke Ontology Service</c>,
/// the identity that runs a non-routine IP close's one transaction) holds on the IP tables EXACTLY <see cref="IpCloseGrant"/>, every one at
/// Global (an application user), and nothing else on any IP table: no Create, Delete, Assign, Share or Read, and no Write beyond the right.
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI). The live role is changed only by
/// <c>scripts/Set-OntologyWriterIpCloseGrant.ps1</c> (dry run by default), through uac-r2's gate with the owner's OK.
/// </summary>
/// <remarks>
/// <para><b>Why each grant</b> (Dataverse: setting a lookup needs Append on the referencing row and AppendTo on the referenced row):</para>
/// <list type="bullet">
/// <item><c>prvWritesprk_ipright</c>: the version-conditional update of the right's stage, closed reason and derived status.</item>
/// <item><c>prvAppendsprk_ipright</c>: that update sets two lookups on the right (stage, closed reason). Not in uac-r2's first list; Dataverse
/// refuses the update without it (0x80040220), so it is part of the same grant (stated in the slice B report).</item>
/// <item><c>prvAppendTosprk_ipstage_ref</c>, <c>prvAppendTosprk_ipclosedreason_ref</c>: the targets of those two lookups.</item>
/// <item><c>prvAppendTosprk_ipright</c>, <c>prvAppendTosprk_ipfamily</c>: the Decision Record's <c>sprk_regardingipright</c> and family stamp
/// (slice A's pending grants; <c>OntologyWriterAppendToGuardTests</c> requires them too).</item>
/// </list>
/// <para><c>prvAppendsprk_DecisionRecord</c> (the record's own lookups) was already held and is not an IP table privilege.</para>
/// <para>An IP table is any <c>sprk_ip*</c> table: a privilege name <c>prv{Verb}sprk_ip...</c>, matched case-insensitively.</para>
/// </remarks>
public class IpCloseWriterRoleGuardTests
{
    private const string WriterRoleFile = "Spaarke Ontology Service.xml";

    /// <summary>The exact IP grant of the writer role, all at Global.</summary>
    internal static readonly IReadOnlyList<string> IpCloseGrant =
    [
        "prvWritesprk_ipright",
        "prvAppendsprk_ipright",
        "prvAppendTosprk_ipright",
        "prvAppendTosprk_ipfamily",
        "prvAppendTosprk_ipstage_ref",
        "prvAppendTosprk_ipclosedreason_ref",
    ];

    private const string RequiredDepth = "Global";

    private static readonly Regex IpTablePrivilege = new(
        "^prv(Create|Read|Write|Delete|Append|AppendTo|Assign|Share)sprk_ip", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string RolePath =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Roles", WriterRoleFile);

    [Fact(DisplayName = "Ontology writer role: holds exactly the IP close grant on IP tables, each at Global, and nothing else on any IP table")]
    public void WriterRoleHoldsExactlyTheIpCloseGrant()
    {
        Assert.True(File.Exists(RolePath), $"Writer role source not found at {RolePath}.");
        var problems = Problems(File.ReadAllText(RolePath));

        Assert.True(problems.Count == 0,
            "The ontology writer role's IP privileges differ from the IP close grant uac-r2 accepted (task 023 criterion 4). Any change needs "
            + "uac-r2's sign-off and an update of this list and scripts/Set-OntologyWriterIpCloseGrant.ps1:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close role guard: the operator script grants exactly the same six privileges")]
    public void TheOperatorScriptGrantsTheSameList()
    {
        var script = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "Set-OntologyWriterIpCloseGrant.ps1"));
        var named = Regex.Matches(script, @"Name = '(prv[A-Za-z]+sprk_ip[a-z_]*)'").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(IpCloseGrant.OrderBy(n => n, StringComparer.Ordinal), named.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP close role guard: the operator script's -Rollback removes only the six, dry run first, and reads back (uac-r2 review item 4)")]
    public void TheOperatorScriptRollsBackOnlyTheGrant()
    {
        var script = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "Set-OntologyWriterIpCloseGrant.ps1"));

        var problems = RollbackProblems(script);
        Assert.True(problems.Count == 0, "scripts/Set-OntologyWriterIpCloseGrant.ps1 -Rollback:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP close role guard control (must fire): a rollback with no dry run, a second removal, a removal outside the six, or no read-back")]
    public void RollbackCheckFiresOnEachUnsafeShape()
    {
        var script = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "Set-OntologyWriterIpCloseGrant.ps1"));
        Assert.Empty(RollbackProblems(script));

        Assert.NotEmpty(RollbackProblems(script.Replace("[switch]$Rollback", "[switch]$Undo")));
        Assert.NotEmpty(RollbackProblems(script.Replace("    if ($IsDryRun) {\n        Write-Host \"`nROLLBACK DRY RUN", "    if ($false) {\n        Write-Host \"`nROLLBACK DRY RUN")
            .Replace("    if ($IsDryRun) {\r\n        Write-Host \"`nROLLBACK DRY RUN", "    if ($false) {\r\n        Write-Host \"`nROLLBACK DRY RUN")));
        Assert.NotEmpty(RollbackProblems(script.Replace("foreach ($p in $present)", "foreach ($p in $held)")));
        Assert.NotEmpty(RollbackProblems(script + "\nInvoke-RestMethod -Method Post -Uri \"$Api/roles($roleId)/Microsoft.Dynamics.CRM.RemovePrivilegeRole\"\n"));
        Assert.NotEmpty(RollbackProblems(script.Replace("$stillHeld = @($present | Where-Object { $afterIds -contains $_.Id })", "$stillHeld = @()")));
    }

    /// <summary>The rollback's shape: a <c>-Rollback</c> switch; exactly one <c>RemovePrivilegeRole</c>, inside <c>if ($Rollback)</c>, after the
    /// rollback's dry-run exit, looping over <c>$present</c> (the six held at Global); a read-back that fails when any is still held.</summary>
    private static List<string> RollbackProblems(string script)
    {
        var problems = new List<string>();
        if (!script.Contains("[switch]$Rollback", StringComparison.Ordinal))
            problems.Add("no [switch]$Rollback parameter");

        var removals = Regex.Matches(script, "RemovePrivilegeRole\"").Count;
        if (removals != 1)
            problems.Add($"{removals} RemovePrivilegeRole calls (expected exactly 1, in the rollback)");

        var block = script.IndexOf("\nif ($Rollback) {", StringComparison.Ordinal); // the top-level block, not the mode line's elseif
        var dryRun = script.IndexOf("    if ($IsDryRun) {", block < 0 ? 0 : block, StringComparison.Ordinal);
        var loop = script.IndexOf("foreach ($p in $present)", block < 0 ? 0 : block, StringComparison.Ordinal);
        var remove = script.IndexOf("RemovePrivilegeRole\"", block < 0 ? 0 : block, StringComparison.Ordinal);
        if (block < 0 || dryRun < 0 || loop < 0 || remove < 0 || !(block < dryRun && dryRun < loop && loop < remove))
            problems.Add("the removal is not inside if ($Rollback), after its dry-run exit, looping over $present (the six held)");
        if (!script.Contains("$stillHeld = @($present | Where-Object { $afterIds -contains $_.Id })", StringComparison.Ordinal))
            problems.Add("no read-back that fails when one of the six is still held");

        return problems;
    }

    [Fact(DisplayName = "IP close role guard control (must fire): an extra IP privilege, a wrong depth and a missing grant are each reported")]
    public void GuardFiresOnExtraWrongDepthAndMissing()
    {
        var complete = RoleWith(IpCloseGrant.Select(p => (p, RequiredDepth)));
        Assert.Empty(Problems(complete));

        foreach (var extra in new[] { "prvCreatesprk_ipright", "prvDeletesprk_IpRight", "prvAssignsprk_ipright", "prvSharesprk_ipfamily",
                     "prvReadsprk_ipright", "prvWritesprk_ipfamily", "PRVWRITESPRK_IPPARTY", "prvAppendsprk_ipstage_ref" })
        {
            var problems = Problems(RoleWith(IpCloseGrant.Select(p => (p, RequiredDepth)).Append((extra, RequiredDepth))));
            Assert.True(problems.Count == 1 && problems[0].Contains(extra, StringComparison.Ordinal), $"Extra '{extra}' not reported alone: {string.Join("; ", problems)}");
        }

        foreach (var grant in IpCloseGrant)
        {
            var wrongDepth = Problems(RoleWith(IpCloseGrant.Select(p => (p, p == grant ? "Deep" : RequiredDepth))));
            Assert.True(wrongDepth.Count == 1 && wrongDepth[0].Contains(grant, StringComparison.Ordinal), $"Depth of '{grant}' not reported.");

            var missing = Problems(RoleWith(IpCloseGrant.Where(p => p != grant).Select(p => (p, RequiredDepth))));
            Assert.True(missing.Count == 1 && missing[0].Contains(grant, StringComparison.Ordinal), $"Missing '{grant}' not reported.");
        }
    }

    [Fact(DisplayName = "IP close role guard control (must not fire): other tables, look-alikes and case differences are not IP privileges")]
    public void GuardIgnoresOtherTablesAndLookAlikes()
    {
        var role = RoleWith(IpCloseGrant.Select(p => (p.ToUpperInvariant(), RequiredDepth))
            .Concat([
                ("prvWritesprk_Signal", "Global"), ("prvCreatesprk_DecisionRecord", "Global"), ("prvAppendsprk_DecisionRecord", "Global"),
                ("prvReadsprk_Invoice", "Global"), ("xprvWritesprk_ipright", "Global"), ("prvWritesprk_invoiceip", "Global"),
                ("prvReadPluginAssembly", "Global"),
            ]));

        Assert.Empty(Problems(role));
    }

    /// <summary>Every difference between the role's IP privileges and <see cref="IpCloseGrant"/> at Global, one line each.</summary>
    internal static List<string> Problems(string roleXml)
    {
        var held = XDocument.Parse(roleXml).Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .Where(p => IpTablePrivilege.IsMatch(p.Name))
            .ToList();

        var problems = new List<string>();
        foreach (var (name, level) in held)
        {
            if (!IpCloseGrant.Contains(name, StringComparer.OrdinalIgnoreCase))
                problems.Add($"not in the IP close grant: {name} ({level})");
            else if (!string.Equals(level, RequiredDepth, StringComparison.OrdinalIgnoreCase))
                problems.Add($"wrong depth: {name} ({level}), expected {RequiredDepth}");
        }

        foreach (var grant in IpCloseGrant)
        {
            if (!held.Any(h => string.Equals(h.Name, grant, StringComparison.OrdinalIgnoreCase)))
                problems.Add($"missing: {grant}");
        }

        return problems;
    }

    private static string RoleWith(IEnumerable<(string Name, string Level)> privileges) =>
        "<Role name=\"Spaarke Ontology Service\"><RolePrivileges>"
        + string.Concat(privileges.Select(p => $"<RolePrivilege name=\"{p.Name}\" level=\"{p.Level}\" />"))
        + "</RolePrivileges></Role>";
}
