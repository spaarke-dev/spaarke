using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ISS-084 (#4466; uac-r2 ruling 2026-12-22): rate cards, rates and timekeepers are published, changed and approved only by the BFF
/// (RateCardImportService), so no source role gives a person a way around its checks.
/// On the three tables every privilege except Read is refused for every source role, at any depth; Create alone is allowed, and only for the
/// Billing Administrator (the marker the routes ask for).
/// <list type="bullet">
/// <item><b>No Write</b> on <c>sprk_ratecard</c>, <c>sprk_ratecardrate</c> or <c>sprk_timekeeper</c>, at any depth. Imported rows are owned by
/// the importing user's default team, which even Basic reaches: a holder could set a card to Published without the overlap check, change a
/// published rate, or approve a timekeeper, directly in Dataverse.</item>
/// <item><b>No Append</b> on <c>sprk_ratecardrate</c> or <c>sprk_timekeeper</c>. It is what stops a natively created rate from naming a card, and
/// a natively created timekeeper from naming a firm (the timekeeper matching uses a timekeeper only for its firm).</item>
/// <item><b>No Delete, AppendTo, Assign or Share</b>: Delete removes a published rate; the others are used by nothing and would only widen who can.</item>
/// </list>
/// Enforced by: this guard. Maintenance: a role that must hold one of these is listed in <see cref="Exceptions"/> with its reason, only with
/// uac-r2's written agreement.
/// </summary>
/// <remarks>Same scan as <see cref="ProcedureRolePrivilegeGuardTests"/>: every <c>src/dataverse/solutions/**/Roles/*.xml</c>, any depth, exact
/// match on <c>prv{Verb}{table}</c>, case-insensitive. The Billing Administrator's own exact set is pinned by
/// <see cref="RuleSetRolePrivilegeGuardTests"/>. Per <c>tests/CLAUDE.md</c> "Structural fitness functions" this file is MAINTAIN-class.</remarks>
public class RateCardRolePrivilegeGuardTests
{
    /// <summary>The three rate card tables (logical names).</summary>
    internal static readonly string[] Tables = ["sprk_ratecard", "sprk_ratecardrate", "sprk_timekeeper"];

    private const string BillingAdministrator = "Spaarke Billing Administrator";

    private static readonly string[] Verbs = ["Create", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"];

    private static readonly Regex Forbidden = new(
        $"^prv(?<verb>{string.Join('|', Verbs)})({string.Join('|', Tables)})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Every privilege but Read; Create passes for the Billing Administrator alone.</summary>
    private static bool IsForbidden(string role, string privilege) =>
        Forbidden.Match(privilege) is { Success: true } match
        && !(role == BillingAdministrator && string.Equals(match.Groups["verb"].Value, "Create", StringComparison.OrdinalIgnoreCase));

    /// <summary>One role allowed to hold one forbidden privilege, and why. The role name is matched exactly, the privilege in any casing.</summary>
    internal sealed record NamedException(string Role, string Privilege, string Reason);

    /// <summary>The agreed exceptions. None.</summary>
    private static readonly NamedException[] Exceptions = [];

    [Fact(DisplayName = "ISS-084: on the rate card tables no source role holds anything but Read, and the Billing Administrator Create")]
    public void NoSourceRoleWritesTheRateCardTables()
    {
        var root = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
        var roles = ProcedureRolePrivilegeGuardTests.RoleFiles(root)
            .Select(path => (Path: Path.GetRelativePath(SourceScan.RepoRoot, path), Xml: File.ReadAllText(path)))
            .ToList();
        Assert.True(roles.Count >= 13,
            $"Scanner found only {roles.Count} role definitions under {root}/**/Roles (expected >= 13). Repo root resolved to '{SourceScan.RepoRoot}'.");
        // Non-vacuity: the scan reads privileges on each of the three tables (Core and Basic User hold Read on them).
        foreach (var table in Tables)
        {
            Assert.Contains(roles, r => Privileges(r.Xml).Any(p => string.Equals(p.Name, $"prvRead{table}", StringComparison.OrdinalIgnoreCase)));
        }

        var violations = roles.SelectMany(r => Violations(r.Xml, Exceptions).Select(v => $"{r.Path}: {v}")).ToList();
        Assert.True(violations.Count == 0,
            "A source role can change rate cards, rates or timekeepers directly in Dataverse, past the BFF's checks (ISS-084, uac-r2 ruling "
            + "2026-12-22). Remove the grant, or agree a named exception with uac-r2:\n  " + string.Join("\n  ", violations));

        // An exception needs a reason, and one that no role uses is stale.
        Assert.All(Exceptions, e => Assert.False(string.IsNullOrWhiteSpace(e.Reason), $"{e.Role}: {e.Privilege} has no reason"));
        Assert.All(Exceptions, e => Assert.True(roles.Any(r => Violations(r.Xml, []).Count > Violations(r.Xml, [e]).Count),
            $"{e.Role}: {e.Privilege} is excepted but no source role holds it"));
    }

    [Fact(DisplayName = "ISS-084 must-fire: every forbidden privilege is reported for any role, at any depth and casing")]
    public void GuardFiresOnEveryForbiddenPrivilege()
    {
        foreach (var (verb, privilege) in
                 from v in new[] { "Create", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" }
                 from table in new[] { "sprk_ratecard", "sprk_ratecardrate", "sprk_Timekeeper" }
                 select (v, $"prv{v}{table}"))
        {
            foreach (var spelled in new[] { privilege, privilege.ToLowerInvariant(), privilege.ToUpperInvariant() })
            {
                foreach (var depth in new[] { "Basic", "Local", "Deep", "Global" })
                {
                    Assert.Equal($"Spaarke Core User: {spelled} ({depth})", Assert.Single(Violations(Role("Spaarke Core User", (spelled, depth)), [])));
                }
            }

            Assert.Equal(verb == "Create" ? 0 : 1, Violations(Role(BillingAdministrator, (privilege, "Basic")), []).Count);
        }

        Assert.Single(Violations(Role("Spaarke Billing Administrator Copy", ("prvCreatesprk_ratecard", "Basic")), []));
    }

    [Fact(DisplayName = "ISS-084 must-not-fire: Read, the Billing Administrator's Create and look-alike names pass; a named exception covers only its own role and privilege")]
    public void GuardAllowsTheOtherPrivileges_AndANamedExceptionOnly()
    {
        Assert.Empty(Violations(Role("Spaarke Core User",
            ("prvReadsprk_ratecard", "Deep"), ("prvReadsprk_ratecardrate", "Deep"), ("prvReadsprk_Timekeeper", "Deep"),
            ("prvWritesprk_ratecardx", "Basic"), ("prvWritesprk_timekeeperrole", "Basic"), ("prvWritesprk_matter", "Deep")), []));
        Assert.Empty(Violations(Role(BillingAdministrator,
            ("prvCreatesprk_ratecard", "Basic"), ("prvCreatesprk_ratecardrate", "Basic"), ("prvCreatesprk_Timekeeper", "Basic")), []));

        NamedException[] seeded = [new("Seeded Role", "prvWritesprk_timekeeper", "seeded")];
        Assert.Empty(Violations(Role("Seeded Role", ("prvWritesprk_Timekeeper", "Basic")), seeded));
        Assert.Single(Violations(Role("Seeded Role Copy", ("prvWritesprk_Timekeeper", "Basic")), seeded));
        Assert.Single(Violations(Role("Seeded Role", ("prvAppendsprk_Timekeeper", "Basic")), seeded));
    }

    /// <summary>The forbidden privileges one role definition holds and no exception names, as "role: name (level)".</summary>
    private static List<string> Violations(string roleXml, IReadOnlyCollection<NamedException> exceptions)
    {
        var role = (string?)XDocument.Parse(roleXml).Root?.Attribute("name") ?? string.Empty;
        return Privileges(roleXml)
            .Where(p => IsForbidden(role, p.Name))
            .Where(p => !exceptions.Any(e => e.Role == role && string.Equals(e.Privilege, p.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(p => $"{role}: {p.Name} ({p.Level})")
            .ToList();
    }

    private static List<(string Name, string Level)> Privileges(string roleXml) =>
        XDocument.Parse(roleXml).Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .ToList();

    private static string Role(string name, params (string Privilege, string Level)[] privileges) =>
        new XElement("Role", new XAttribute("name", name),
            new XElement("RolePrivileges", privileges.Select(p =>
                new XElement("RolePrivilege", new XAttribute("name", p.Privilege), new XAttribute("level", p.Level))))).ToString();
}
