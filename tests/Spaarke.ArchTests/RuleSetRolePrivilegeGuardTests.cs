using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 task 120: only billing roles read rule sets (owner decision D-185, #2285), and the billing-admin marker (Write on
/// <c>sprk_ruleset</c>, D-76 / D-108, <c>BillingAdminAuthorization</c>) is held by exactly one source-controlled role.
/// <list type="bullet">
/// <item>No Spaarke role other than "Spaarke Billing Administrator" holds any privilege on <c>sprk_ruleset</c> (Core and Basic User lost
/// Read in task 120; Console, Ontology Administrator, Ontology Service and every other role hold none).</item>
/// <item>"Spaarke Billing Administrator" holds exactly Read at Deep (EB-D-162) and Create, Write, Append and AppendTo at Basic on
/// <c>sprk_ruleset</c>, <c>sprk_Policy</c> and <c>sprk_PolicyVersion</c>, and nothing else beyond the platform defaults every Spaarke role
/// export carries, plus the Procedure grants: Create, Read and Write on <c>sprk_procedure</c> and Read on <c>sprk_procedureversion</c>, all
/// at Global (task 121, D-76, after uac-r2 task 191; uac-r2 e876f5b6ff; they replace the 089e and 084f Reads at Deep), and Read on
/// <c>sprk_procedureassignment</c> at Deep (task 084f, EB-D-220: the record-level Procedure routes ask the caller's Read on every row they
/// expose; 121 adds nothing there, uac-r2 ca894866e3). No Delete, Assign or Share; nothing else on the Procedure tables
/// (<see cref="ProcedureRolePrivilegeGuardTests"/> pins the same grants). On the rate card tables exactly Create at Basic (ISS-084, uac-r2 ruling
/// 2026-12-22), the marker the rate card routes ask for, and never another verb (<see cref="RateCardNeverFindings"/>). Basic, not
/// Global, on the rule tables (uac-r2 review of task 120): the BFF asks for Create / Write only as markers at any depth (D-108) and writes
/// these tables app-only (D-173); at Global a billing admin could create or edit any rule set or policy natively, past RuleSetService (ADR-002).</item>
/// </list>
/// </summary>
/// <remarks>
/// Same scan as <see cref="ProcedureRolePrivilegeGuardTests"/>: every <c>src/dataverse/solutions/**/Roles/*.xml</c>, any depth, exact
/// match on <c>prv{Action}sprk_ruleset</c>, case-insensitive. The live half is <c>scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1
/// -Verify</c>. Per <c>tests/CLAUDE.md</c> "Structural fitness functions" this file is MAINTAIN-class.
/// </remarks>
public class RuleSetRolePrivilegeGuardTests
{
    private const string BillingAdministrator = "Spaarke Billing Administrator";

    private static readonly Regex AnyOnRuleSet = new(
        "^prv(Create|Read|Write|Delete|Append|AppendTo|Assign|Share)sprk_ruleset$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// D-76 / D-108 with uac-r2's depths: name (live privilege-name casing, as <c>BillingAdminAuthorization</c>) -> level, read from
    /// <c>config/billing-admin-role-grants.json</c> (its <c>adminTables</c> x <c>adminVerbs</c>, its <c>procedureGrants</c> and its <c>rateCardGrants</c>; the reasons
    /// are cited there). Read is Deep; the markers are Basic. Global Read (task 120, kept by EB-D-150) reached the Secure Record business
    /// unit under every layout, and with task 089 a Secure record's rule set and record rules live there; the owner lowered it to Deep
    /// (EB-D-162, 2026-10-27), which stops at the admin's business-unit subtree once UAC design section 5.2 makes Secure a sibling. The
    /// Procedure grants are task 121's Create, Read and Write on the Procedure and Read on the Procedure Version at Global (uac-r2
    /// e876f5b6ff) and task 084f's Read on the Procedure Assignment at Deep (EB-D-220; uac-r2 ca894866e3).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> BillingAdminSet = BillingAdminRoleGrants.Live.RoleSet;

    /// <summary>
    /// What Dataverse puts on every role it creates or extends (plugin-metadata reads at create; <c>AddPrivilegesRole</c> re-injects the
    /// SharePoint four): docs/guides/SECURE-PROJECT-ENVIRONMENT-SETUP.md section 5.4, and every Spaarke role export in this folder. Read
    /// from <c>config/billing-admin-role-grants.json</c> <c>platformDefaults</c>, the list the script uses.
    /// </summary>
    private static readonly IReadOnlyList<string> PlatformDefaults = BillingAdminRoleGrants.Live.PlatformDefaults;

    [Fact(DisplayName = "120 / D-185: only Spaarke Billing Administrator holds a privilege on sprk_ruleset")]
    public void SourceRolesGrantRuleSetPrivilegesOnlyToTheBillingAdministrator()
    {
        var roles = SourceRoles();
        Assert.Contains(roles, r => r.Name == BillingAdministrator); // non-vacuity: the one allowed holder is scanned

        var violations = roles.SelectMany(r => Violations(r.Xml).Select(v => $"{r.RelativePath}: {v}")).ToList();

        Assert.True(violations.Count == 0,
            "A Spaarke role other than Spaarke Billing Administrator grants a privilege on sprk_ruleset. Owner decision D-185 (#2285): only "
            + "billing roles read rule sets, and Write on sprk_ruleset is the billing-admin marker (D-76). Remove the grant, or take the change "
            + "to the owner:\n  " + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "120 / D-76 / D-108: Spaarke Billing Administrator holds exactly the billing-admin set (Read Deep, markers Basic)")]
    public void BillingAdministratorHoldsExactlyTheBillingAdminSetAtItsDepths()
    {
        var role = Assert.Single(SourceRoles(), r => r.Name == BillingAdministrator);
        var (missing, extra) = ExactSetFindings(role.Xml);

        Assert.True(missing.Count == 0 && extra.Count == 0,
            $"{role.RelativePath} must hold exactly Read at Deep (EB-D-162) and Create, Write, Append and AppendTo at Basic on sprk_ruleset, sprk_Policy "
            + "and sprk_PolicyVersion (live name casing; uac-r2: Global markers would let a billing admin write past RuleSetService), plus only "
            + "the platform defaults, Create/Read/Write on sprk_procedure and Read on sprk_procedureversion at Global (121), and Read at Deep on "
            + "sprk_procedureassignment (084f), and Create at Basic on sprk_ratecard, sprk_ratecardrate and sprk_Timekeeper (ISS-084); no Delete, "
            + "Assign or Share, and nothing else on the Procedure or rate card tables.\n  missing or at another "
            + "depth: " + string.Join(", ", missing)
            + "\n  not allowed: " + string.Join(", ", extra));
    }

    /// <summary>The verbs the Billing Administrator never holds on a rate card table (uac-r2 ruling 2026-12-22), hard-coded so the rule does not
    /// rest on the grants file.</summary>
    private static readonly Regex RateCardNever = new(
        $"^prv(Write|Append|AppendTo|Assign|Share|Delete)({string.Join('|', RateCardRolePrivilegeGuardTests.Tables)})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static List<string> RateCardNeverFindings(string roleXml) =>
        Privileges(roleXml).Where(p => RateCardNever.IsMatch(p.Name)).Select(p => $"{p.Name} ({p.Level})").ToList();

    [Fact(DisplayName = "ISS-084: Spaarke Billing Administrator holds no Write, Append, AppendTo, Assign, Share or Delete on the rate card tables")]
    public void BillingAdministratorHoldsNoWriteOnTheRateCardTables()
    {
        var role = Assert.Single(SourceRoles(), r => r.Name == BillingAdministrator);
        // Non-vacuity: the role does hold the three Create markers, so the scan reads the privileges it judges.
        foreach (var table in RateCardRolePrivilegeGuardTests.Tables)
        {
            Assert.Contains(Privileges(role.Xml), p => p.Level == "Basic" && string.Equals(p.Name, $"prvCreate{table}", StringComparison.OrdinalIgnoreCase));
        }

        var findings = RateCardNeverFindings(role.Xml);
        Assert.True(findings.Count == 0,
            $"{role.RelativePath}: at Basic these reach imported rows owned by the administrator's default team, so a card could be published or "
            + "changed past the checks (ISS-084, uac-r2 ruling 2026-12-22). Remove them:\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "ISS-084 must-fire: each of those verbs on each rate card table is reported at any casing; Create, Read and look-alikes are not")]
    public void RateCardNeverFindingsFireOnEveryVerbAndTable()
    {
        foreach (var table in RateCardRolePrivilegeGuardTests.Tables)
        {
            foreach (var verb in new[] { "Write", "Append", "AppendTo", "Assign", "Share", "Delete" })
            {
                Assert.Single(RateCardNeverFindings(BillingAdminRole([($"prv{verb}{table}", "Basic")])));
                Assert.Single(RateCardNeverFindings(BillingAdminRole([($"prv{verb}{table}".ToUpperInvariant(), "Basic")])));
            }

            Assert.Empty(RateCardNeverFindings(BillingAdminRole([($"prvCreate{table}", "Basic"), ($"prvRead{table}", "Deep"), ($"prvWrite{table}x", "Basic")])));
        }
    }

    [Fact(DisplayName = "120 must-fire: Core User holding Read on sprk_ruleset is reported; a look-alike name is not")]
    public void GuardFiresWhenCoreUserHoldsRuleSetRead()
    {
        const string role = """
            <Role id="{75e1b627-2ab6-f111-aaad-0022482913fc}" name="Spaarke Core User">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_ruleset" level="Deep" />
                <RolePrivilege name="prvReadsprk_rulesetx" level="Deep" />
                <RolePrivilege name="prvReadsprk_Policy" level="Deep" />
              </RolePrivileges>
            </Role>
            """;

        var found = Violations(role);

        var only = Assert.Single(found);
        Assert.Contains("Spaarke Core User", only, StringComparison.Ordinal);
        Assert.Contains("prvReadsprk_ruleset (Deep)", only, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "120 must-fire: the Billing Administrator exact set reports a wrong depth and an extra privilege; the exact set does not")]
    public void ExactSetCheckFiresOnAWrongDepthAndAnExtraPrivilege()
    {
        var exact = BillingAdminSet.Select(p => (p.Key, p.Value)).Concat(PlatformDefaults.Select(d => (d, "Global"))).ToList();

        var clean = ExactSetFindings(BillingAdminRole(exact));
        Assert.Empty(clean.Missing);
        Assert.Empty(clean.Extra);

        var wrongDepth = ExactSetFindings(BillingAdminRole(exact.Select(p => p.Item1 == "prvReadsprk_Policy" ? (p.Item1, "Global") : p).ToList()));
        Assert.Equal("prvReadsprk_Policy at Deep (held at Global)", Assert.Single(wrongDepth.Missing));
        Assert.Empty(wrongDepth.Extra);

        var extraPrivilege = ExactSetFindings(BillingAdminRole(exact.Append(("prvDeletesprk_ruleset", "Basic")).ToList()));
        Assert.Empty(extraPrivilege.Missing);
        Assert.Equal("prvDeletesprk_ruleset (Basic)", Assert.Single(extraPrivilege.Extra));

        // Task 121 and ISS-084: each Procedure and rate card grant (config/billing-admin-role-grants.json procedureGrants, rateCardGrants) is
        // part of the set: missing, or at any other depth (the old Deep included), it is reported.
        Assert.NotEmpty(BillingAdminRoleGrants.Live.ProcedureGrants);
        Assert.NotEmpty(BillingAdminRoleGrants.Live.RateCardGrants);
        foreach (var grant in BillingAdminRoleGrants.Live.ProcedureGrants.Concat(BillingAdminRoleGrants.Live.RateCardGrants))
        {
            var (privilege, depth) = (grant.Privilege, grant.Depth);
            var missingGrant = ExactSetFindings(BillingAdminRole(exact.Where(p => p.Item1 != privilege).ToList()));
            Assert.Equal($"{privilege} at {depth}", Assert.Single(missingGrant.Missing));
            Assert.Empty(missingGrant.Extra);
            foreach (var other in BillingAdminRoleGrants.Depths.Where(d => d != depth))
            {
                var otherDepth = ExactSetFindings(BillingAdminRole(exact.Select(p => p.Item1 == privilege ? (p.Item1, other) : p).ToList()));
                Assert.Equal($"{privilege} at {depth} (held at {other})", Assert.Single(otherDepth.Missing));
            }
        }

        // ... and any other privilege on the Procedure or rate card tables is an extra (Delete on the Procedure; Write on the Version or the
        // Assignment; Write on a card or a timekeeper).
        foreach (var privilege in new[] { "prvDeletesprk_procedure", "prvWritesprk_procedureversion", "prvWritesprk_procedureassignment", "prvCreatesprk_procedureassignment", "prvWritesprk_ratecard", "prvWritesprk_Timekeeper" })
        {
            var extra = ExactSetFindings(BillingAdminRole(exact.Append((privilege, "Basic")).ToList()));
            Assert.Equal($"{privilege} (Basic)", Assert.Single(extra.Extra));
        }
    }

    [Fact(DisplayName = "120 must-not-fire: the holder check skips the Billing Administrator role by name")]
    public void HolderCheckSkipsTheBillingAdministrator()
    {
        var role = BillingAdminRole(new List<(string, string)> { ("prvReadsprk_ruleset", "Global"), ("prvWritesprk_ruleset", "Basic") });

        Assert.Empty(Violations(role));
        Assert.Equal(2, Violations(role.Replace(BillingAdministrator, "Spaarke Billing Administrator Copy", StringComparison.Ordinal)).Count);
    }

    private static string BillingAdminRole(IEnumerable<(string Name, string Level)> privileges) =>
        new XElement("Role", new XAttribute("name", BillingAdministrator),
            new XElement("RolePrivileges", privileges.Select(p =>
                new XElement("RolePrivilege", new XAttribute("name", p.Name), new XAttribute("level", p.Level))))).ToString();

    /// <summary>The Billing Administrator exact-set check on one role definition: set members missing or at another depth, and privileges
    /// outside the set and the platform defaults.</summary>
    private static (List<string> Missing, List<string> Extra) ExactSetFindings(string roleXml) =>
        ExactSetFindings(roleXml, BillingAdminSet, PlatformDefaults);

    /// <summary>The same check against a given set and platform-default list (<see cref="BillingAdminRoleGrantsFileGuardTests"/>
    /// reuses it to compare the grants file with the role source).</summary>
    internal static (List<string> Missing, List<string> Extra) ExactSetFindings(
        string roleXml, IReadOnlyDictionary<string, string> set, IReadOnlyCollection<string> platformDefaults)
    {
        var held = Privileges(roleXml);
        var missing = set
            .Where(p => !held.Any(h => h.Name == p.Key && h.Level == p.Value))
            .Select(p => $"{p.Key} at {p.Value}{string.Concat(held.Where(h => h.Name == p.Key).Select(h => $" (held at {h.Level})"))}")
            .ToList();
        var extra = held
            .Where(h => !set.ContainsKey(h.Name) && !platformDefaults.Contains(h.Name, StringComparer.Ordinal))
            .Select(h => $"{h.Name} ({h.Level})")
            .ToList();
        return (missing, extra);
    }

    private sealed record SourceRole(string RelativePath, string Name, string Xml);

    private static List<SourceRole> SourceRoles()
    {
        var root = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
        var roles = ProcedureRolePrivilegeGuardTests.RoleFiles(root)
            .Select(path =>
            {
                var xml = File.ReadAllText(path);
                return new SourceRole(
                    Path.GetRelativePath(SourceScan.RepoRoot, path), (string?)XDocument.Parse(xml).Root?.Attribute("name") ?? string.Empty, xml);
            })
            .ToList();
        Assert.True(roles.Count >= 13,
            $"Scanner found only {roles.Count} role definitions under {root}/**/Roles (expected >= 13). Repo root resolved to '{SourceScan.RepoRoot}'.");
        return roles;
    }

    private static List<(string Name, string Level)> Privileges(string roleXml) =>
        XDocument.Parse(roleXml).Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .ToList();

    /// <summary>The sprk_ruleset grants in one role definition held by a role other than the Billing Administrator, as "role: name (level)".</summary>
    internal static List<string> Violations(string roleXml)
    {
        var roleName = (string?)XDocument.Parse(roleXml).Root?.Attribute("name") ?? string.Empty;
        if (roleName == BillingAdministrator)
        {
            return new List<string>();
        }

        return Privileges(roleXml)
            .Where(p => AnyOnRuleSet.IsMatch(p.Name))
            .Select(p => $"{roleName}: {p.Name} ({p.Level})")
            .ToList();
    }
}
