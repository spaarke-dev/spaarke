using System.Text.RegularExpressions;
using System.Xml.Linq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 046 (unified-access-control-r2 condition on the two IP roles, 2026-12-11): the Spaarke IP User and Spaarke IP
/// Administrator role files in the solution source hold only the depths the design allows. Two parts, each run over BOTH roles:
/// <list type="number">
/// <item><b>No Global on a record table (NFR-05).</b> The only Global the roles may hold is on the reference tables (organisation-owned) and
/// the platform defaults every Spaarke role carries; every record table is Deep or lower. No Delete, Assign or Share on any table.</item>
/// <item><b>Every IP table the roles read at Deep is graded by the Secure Record census.</b> The census
/// (<see cref="SecureBuRoleDepthAssertion"/> clause 1, run by <c>SecureRecordIsolationCensusJob</c>) grades the tables of
/// <c>config/secure-record-owner-role.json</c>; this guard shows that every IP table the roles read at Deep is one the census grades,
/// so a new IP table the roles read is not silently outside it.</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI), with must-fire and must-not-fire controls below.
/// </summary>
public class IpRoleSecureRecordDepthGuardTests
{
    internal static readonly string[] IpRoles = ["Spaarke IP User", "Spaarke IP Administrator"];

    /// <summary>The reference tables (organisation-owned): the only tables the IP roles may hold a privilege on at Global.</summary>
    internal static readonly string[] GlobalReferenceTables =
        ["sprk_countryregion_ref", "sprk_ipclosedreason_ref", "sprk_ipfilingtype_ref", "sprk_iplinktype_ref", "sprk_ipstage_ref"];

    /// <summary>The platform privileges every Spaarke role carries at Global (not record tables): plugin metadata reads and SharePoint data.</summary>
    internal static readonly string[] PlatformDefaultGlobal =
    [
        "prvReadPluginAssembly", "prvReadPluginType", "prvReadSdkMessage", "prvReadSdkMessageProcessingStep", "prvReadSdkMessageProcessingStepImage",
        "prvCreateSharePointData", "prvReadSharePointData", "prvWriteSharePointData", "prvReadSharePointDocument",
    ];

    /// <summary>IP tables the roles read at Deep that the census does not grade, each with why (none may be owned by the Secure Record team).</summary>
    internal static readonly IReadOnlyDictionary<string, string> UngradedIpTables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["sprk_ipinventor"] = "a person record the Secure Record owner team does not own (task 051 probe: only the family, class row, design family and design item); "
            + "it is not in config/secure-record-owner-role.json",
    };

    private static readonly Regex Privilege = new(
        "^prv(?<verb>AppendTo|Append|Create|Read|Write|Delete|Assign|Share)(?<table>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string RolePath(string role) =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Roles", role + ".xml");

    private static IEnumerable<(string Name, string Verb, string Table, string Level)> Held(string roleXml) =>
        XDocument.Parse(roleXml).Descendants().Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "None"))
            .Select(p => (p.Name, Match: Privilege.Match(p.Name), p.Level))
            .Where(p => p.Match.Success)
            .Select(p => (p.Name, p.Match.Groups["verb"].Value, p.Match.Groups["table"].Value.ToLowerInvariant(), p.Level));

    /// <summary>The graded tables: every table of the secure-record owner file (roots and children) and the restricted-content tables the census adds.</summary>
    internal static HashSet<string> GradedTables()
    {
        var set = SecureRecordOwnerRoleSet.Parse(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", "secure-record-owner-role.json")));
        return set.Tables.Select(t => t.LogicalName)
            .Concat(SecureBuRoleDepthAssertion.RestrictedContentPrivileges.Select(r => r.LogicalName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Privileges held at Global on anything that is not a reference table or a platform default.</summary>
    internal static List<string> GlobalOnRecordTables(string roleXml) =>
        Held(roleXml)
            .Where(p => string.Equals(p.Level, "Global", StringComparison.OrdinalIgnoreCase))
            .Where(p => !PlatformDefaultGlobal.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
                        && !GlobalReferenceTables.Contains(p.Table, StringComparer.OrdinalIgnoreCase))
            .Select(p => $"{p.Name} at Global")
            .ToList();

    /// <summary>Delete, Assign or Share held at any depth.</summary>
    internal static List<string> DeleteAssignShare(string roleXml) =>
        Held(roleXml).Where(p => p.Verb is "Delete" or "Assign" or "Share").Select(p => $"{p.Name} at {p.Level}").ToList();

    /// <summary>IP record tables (not reference tables) the role reads at Deep or Global that are neither graded nor declared ungraded.</summary>
    internal static List<string> IpTablesReadOutsideTheCensus(string roleXml, ISet<string> graded) =>
        Held(roleXml)
            .Where(p => p.Verb == "Read" && p.Level is "Deep" or "Global" or "Local")
            .Where(p => p.Table.StartsWith("sprk_ip", StringComparison.Ordinal) && !p.Table.EndsWith("_ref", StringComparison.Ordinal))
            .Where(p => !graded.Contains(p.Table) && !UngradedIpTables.ContainsKey(p.Table))
            .Select(p => $"{p.Name} at {p.Level}: {p.Table} is not in the Secure Record census set (config/secure-record-owner-role.json) and not declared ungraded")
            .ToList();

    [Fact(DisplayName = "IP roles: Spaarke IP User and Spaarke IP Administrator hold no Global on any record table (NFR-05) and no Delete, Assign or Share")]
    public void IpRolesHoldNoGlobalOnRecordTablesAndNoDeleteAssignShare()
    {
        foreach (var role in IpRoles)
        {
            var xml = File.ReadAllText(RolePath(role));
            var problems = GlobalOnRecordTables(xml).Concat(DeleteAssignShare(xml)).ToList();
            Assert.True(problems.Count == 0,
                $"{role} holds Global on a record table or "
                + "that the IP roles never hold (Delete, Assign, Share). Global is allowed only on the reference tables and the platform defaults:\n  "
                + string.Join("\n  ", problems));
        }
    }

    [Fact(DisplayName = "IP roles: every IP record table Spaarke IP User and Spaarke IP Administrator read at Deep is graded by the Secure Record census")]
    public void EveryIpTableTheRolesReadIsGradedByTheCensus()
    {
        var graded = GradedTables();
        // Sanity floor: the census set holds the IP tables that carry the Secure Record team's ownership (the guard is not vacuous).
        Assert.All(new[] { "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipownership", "sprk_matter" }, t => Assert.Contains(t, graded));
        var childTables = SecureBuRoleDepthAssertion.GuardedChildTables(SecureRecordOwnerRoleSet.Parse(
            File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", "secure-record-owner-role.json"))));
        Assert.Contains(childTables, t => t.LogicalName == "sprk_ipright"); // clause 1 grades it exactly as it grades a child record table

        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in IpRoles)
        {
            var xml = File.ReadAllText(RolePath(role));
            var problems = IpTablesReadOutsideTheCensus(xml, graded);
            Assert.True(problems.Count == 0, $"{role}:\n  " + string.Join("\n  ", problems));
            read.UnionWith(Held(xml).Where(p => p.Verb == "Read" && p.Level is "Deep" or "Global" or "Local").Select(p => p.Table));
        }

        // A declared-ungraded table that no role reads, or that the census now grades, is a stale exception.
        var stale = UngradedIpTables.Keys.Where(t => !read.Contains(t) || graded.Contains(t)).ToList();
        Assert.True(stale.Count == 0, "Stale ungraded-table exception(s), remove: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP roles guard controls: Global on a record table, a Delete, and an IP table outside the census are reported (must fire); reference-table Global, platform defaults and graded Deep reads are not (must not fire)")]
    public void ControlsFireAndStaySilent()
    {
        var real = File.ReadAllText(RolePath("Spaarke IP User"));
        string With(params (string Name, string Level)[] added)
        {
            var d = XDocument.Parse(real);
            var privileges = d.Descendants().First(e => e.Name.LocalName == "RolePrivileges");
            foreach (var (name, level) in added)
                privileges.Add(new XElement("RolePrivilege", new XAttribute("name", name), new XAttribute("level", level)));
            return d.ToString();
        }

        // Must not fire: the real file.
        Assert.Empty(GlobalOnRecordTables(real));
        Assert.Empty(DeleteAssignShare(real));
        Assert.Empty(IpTablesReadOutsideTheCensus(real, GradedTables()));
        // Must not fire: more Global on a reference table and a platform default.
        Assert.Empty(GlobalOnRecordTables(With(("prvAppendTosprk_iplinktype_ref", "Global"), ("prvReadSdkMessage", "Global"))));

        // Must fire: Global on a core record (IP) table, on a core table outside IP, and a Delete at Basic.
        Assert.Equal(["prvReadsprk_ipfamily at Global"], GlobalOnRecordTables(With(("prvReadsprk_ipfamily", "Global"))).TakeLast(1));
        Assert.Contains("prvReadsprk_Matter at Global", GlobalOnRecordTables(With(("prvReadsprk_Matter", "Global"))));
        Assert.Equal(["prvDeletesprk_ipright at Basic"], DeleteAssignShare(With(("prvDeletesprk_ipright", "Basic"))));

        // Must fire: an IP record table read at Deep that the census does not grade (and is not a declared exception).
        var outside = IpTablesReadOutsideTheCensus(With(("prvReadsprk_ipnewthing", "Deep")), GradedTables());
        Assert.Contains("sprk_ipnewthing", Assert.Single(outside), StringComparison.Ordinal);
        // Must not fire: the declared ungraded inventor, and a Basic-depth read of an ungraded table.
        Assert.Empty(IpTablesReadOutsideTheCensus(With(("prvReadsprk_ipinventor", "Deep"), ("prvReadsprk_ipquiet", "Basic")), GradedTables()));
    }
}
