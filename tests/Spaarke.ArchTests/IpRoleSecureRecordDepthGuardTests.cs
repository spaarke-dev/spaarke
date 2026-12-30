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
/// <para><b>Task 063 (uac-r2 condition 2; owner's OK 2026-12-17): no Create and no Delete on <c>sprk_iprenewal</c>.</b> Renewal rows come only
/// from the BFF's app-only writers (the rules engine's renewal writer and onboarding's import writer), so neither IP role holds Create or Delete
/// on it; Read, Write, Append and AppendTo stay. Two parts: the role files (<see cref="CreateOrDeleteOnEngineCreatedTables"/>; the files carry no
/// renewal privilege today, so this stays true when the table's privileges are next exported) and the one list the roles are applied from,
/// <c>scripts/Set-IpPartySchema.ps1</c> (<see cref="ScriptProblems"/>: the table is in <c>$EngineCreatedTables</c>, not in <c>$CoreTables</c>, and
/// <c>$EngineCreatedVerbs</c> holds exactly Read, Write, Append, AppendTo).</para>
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

    /// <summary>Tables only the BFF's app-only writers create (task 063): no IP role holds Create or Delete on them.</summary>
    internal static readonly string[] EngineCreatedTables = ["sprk_iprenewal"];

    /// <summary>The verbs the roles keep on an engine-created table (task 063).</summary>
    internal static readonly string[] EngineCreatedKeptVerbs = ["Read", "Write", "Append", "AppendTo"];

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

    /// <summary>Create or Delete held at any depth on an engine-created table (task 063).</summary>
    internal static List<string> CreateOrDeleteOnEngineCreatedTables(string roleXml) =>
        Held(roleXml)
            .Where(p => p.Verb is "Create" or "Delete" && EngineCreatedTables.Contains(p.Table, StringComparer.OrdinalIgnoreCase))
            .Select(p => $"{p.Name} at {p.Level}")
            .ToList();

    /// <summary>The filing types: only the BFF's application writes them, so no IP role holds one of <see cref="FilingTypeWriteVerbs"/> on them.</summary>
    internal const string FilingTypeTable = "sprk_ipfilingtype_ref";

    internal static readonly string[] FilingTypeWriteVerbs = ["Create", "Write", "Delete"];

    /// <summary>Create, Write or Delete on the filing types, held at any depth.</summary>
    internal static List<string> FilingTypeWrites(string roleXml) =>
        Held(roleXml).Where(p => FilingTypeWriteVerbs.Contains(p.Verb) && p.Table == FilingTypeTable).Select(p => $"{p.Name} at {p.Level}").ToList();

    /// <summary>The IP roles' Create, Write and Delete on the filing types that <paramref name="expectations"/> does not list as absent, or lists as held.</summary>
    internal static List<string> FilingTypeWritesNotExpectedAbsent(IReadOnlyDictionary<string, FeatureRolePrivilegeGuardTests.RoleExpectation> expectations) =>
        IpRoles.SelectMany(role => FilingTypeWriteVerbs.Select(verb => (Role: role, Privilege: $"prv{verb}{FilingTypeTable}")))
            .Where(p => !expectations.TryGetValue(p.Role, out var e) || !e.Absent.Contains(p.Privilege) || e.Present.ContainsKey(p.Privilege))
            .Select(p => $"{p.Role}: {p.Privilege}").ToList();

    [Fact(DisplayName = "IP roles: no IP role holds Create, Write or Delete on the filing types, in the role files and in the newest expectations file")]
    public void NoIpRoleWritesTheFilingTypes()
    {
        foreach (var role in IpRoles)
            Assert.Empty(FilingTypeWrites(File.ReadAllText(RolePath(role))));

        var directory = Path.Combine(SourceScan.RepoRoot, "scripts", "provisioning", "role-privilege-expectations");
        var newest = FeatureRolePrivilegeGuardTests.NewestExpectationsFile(directory);
        var problems = FilingTypeWritesNotExpectedAbsent(FeatureRolePrivilegeGuardTests.LoadExpectations(newest));
        Assert.True(problems.Count == 0, $"{Path.GetFileName(newest)} must list these as absent:\n  " + string.Join("\n  ", problems));

        // Must fire: each verb in the administrator's file, at any depth and in any case; the expectations of 1.6.0.0, which listed Write as held.
        foreach (var verb in FilingTypeWriteVerbs)
        {
            var changed = XDocument.Parse(File.ReadAllText(RolePath("Spaarke IP Administrator")));
            changed.Descendants().First(e => e.Name.LocalName == "RolePrivileges")
                .Add(new XElement("RolePrivilege", new XAttribute("name", $"prv{verb}sprk_IpFilingType_Ref"), new XAttribute("level", "Basic")));
            Assert.Equal([$"prv{verb}sprk_IpFilingType_Ref at Basic"], FilingTypeWrites(changed.ToString()));
        }

        Assert.Contains("Spaarke IP Administrator: prvWritesprk_ipfilingtype_ref",
            FilingTypeWritesNotExpectedAbsent(FeatureRolePrivilegeGuardTests.LoadExpectations(Path.Combine(directory, "spaarkemaster-1.6.0.0.json"))));
    }

    private static string SetIpPartySchemaScript() =>
        File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "Set-IpPartySchema.ps1"));

    /// <summary>The quoted names of a one-line <c>$Name = @(...)</c> list in the script, or null when the line is not there.</summary>
    private static List<string>? ScriptList(string script, string name)
    {
        var m = Regex.Match(script, @"^\s*\$" + name + @"\s*=\s*@\((?<items>[^)]*)\)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        return m.Success ? Regex.Matches(m.Groups["items"].Value, "'(?<n>[^']+)'").Select(x => x.Groups["n"].Value).ToList() : null;
    }

    /// <summary>What is wrong with how <c>Set-IpPartySchema.ps1</c> grants an engine-created table (task 063): in <c>$CoreTables</c> (which get
    /// Create), missing from <c>$EngineCreatedTables</c>, or <c>$EngineCreatedVerbs</c> not exactly Read, Write, Append, AppendTo.</summary>
    internal static List<string> ScriptProblems(string script)
    {
        var problems = new List<string>();
        var core = ScriptList(script, "CoreTables");
        var engine = ScriptList(script, "EngineCreatedTables");
        var verbs = ScriptList(script, "EngineCreatedVerbs");
        if (core is null) problems.Add("$CoreTables list not found in the script");
        if (engine is null) problems.Add("$EngineCreatedTables list not found in the script");
        if (verbs is null) problems.Add("$EngineCreatedVerbs list not found in the script");
        if (problems.Count > 0) return problems;

        foreach (var t in EngineCreatedTables)
        {
            if (core!.Contains(t, StringComparer.OrdinalIgnoreCase)) problems.Add($"{t} is in $CoreTables, whose verbs include Create");
            if (!engine!.Contains(t, StringComparer.OrdinalIgnoreCase)) problems.Add($"{t} is not in $EngineCreatedTables");
        }
        if (!EngineCreatedKeptVerbs.OrderBy(v => v, StringComparer.Ordinal).SequenceEqual(verbs!.OrderBy(v => v, StringComparer.Ordinal), StringComparer.Ordinal))
            problems.Add("$EngineCreatedVerbs is [" + string.Join(", ", verbs!) + "], expected exactly [" + string.Join(", ", EngineCreatedKeptVerbs) + "] (no Create, no Delete)");
        return problems;
    }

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

    [Fact(DisplayName = "IP roles: Spaarke IP User and Spaarke IP Administrator hold no Create and no Delete on sprk_iprenewal, and Set-IpPartySchema.ps1 grants it Read, Write, Append and AppendTo only (task 063)")]
    public void IpRolesHoldNoCreateOrDeleteOnRenewal()
    {
        foreach (var role in IpRoles)
        {
            var problems = CreateOrDeleteOnEngineCreatedTables(File.ReadAllText(RolePath(role)));
            Assert.True(problems.Count == 0,
                $"{role} holds Create or Delete on sprk_iprenewal; renewal rows come only from the BFF's app-only writers (task 063, uac-r2 condition 2):\n  "
                + string.Join("\n  ", problems));
        }

        var script = ScriptProblems(SetIpPartySchemaScript());
        Assert.True(script.Count == 0, "scripts/Set-IpPartySchema.ps1 would grant Create on sprk_iprenewal (task 063):\n  " + string.Join("\n  ", script));
    }

    /// <summary>
    /// Task 063 (uac-r2 063a AGREE, K2; ruling 2026-12-17 (2)): the IP roles' Create and Delete on <c>sprk_iprenewal</c> that the expectations
    /// <paramref name="expectations"/> do not list as absent, as "role: privilege". A stamp is checked against the newest file
    /// (<c>Test-RolePrivilegeExpectations.ps1</c>), so a Create added there by hand is caught only when the file lists it.
    /// </summary>
    internal static List<string> RenewalCreateDeleteNotExpectedAbsent(IReadOnlyDictionary<string, FeatureRolePrivilegeGuardTests.RoleExpectation> expectations)
    {
        var problems = new List<string>();
        foreach (var role in IpRoles)
            foreach (var table in EngineCreatedTables)
                foreach (var privilege in new[] { $"prvCreate{table}", $"prvDelete{table}" })
                    if (!(expectations.TryGetValue(role, out var e) && e.Absent.Contains(privilege)))
                        problems.Add($"{role}: {privilege}");
        return problems;
    }

    [Fact(DisplayName = "IP roles: the newest role-privilege expectations file lists Create and Delete on sprk_iprenewal as absent for both IP roles (task 063, K2)")]
    public void NewestExpectationsListRenewalCreateAndDeleteAbsent()
    {
        var directory = Path.Combine(SourceScan.RepoRoot, "scripts", "provisioning", "role-privilege-expectations");
        var newest = FeatureRolePrivilegeGuardTests.NewestExpectationsFile(directory);
        var problems = RenewalCreateDeleteNotExpectedAbsent(FeatureRolePrivilegeGuardTests.LoadExpectations(newest));
        Assert.True(problems.Count == 0,
            $"{Path.GetFileName(newest)} must list these as absent (renewal rows come only from the BFF's app-only writers):\n  " + string.Join("\n  ", problems));
    }

    /// <summary>The reference tables both IP roles link to (AppendTo at Global): the three the Create IP Right wizard binds, and the closed reason, because
    /// both roles may close a right (owner, 2026-12-23; DEF-42). Closed: a link type is never linked to by a person.</summary>
    internal static readonly string[] LinkedReferenceTables =
        ["sprk_countryregion_ref", "sprk_ipclosedreason_ref", "sprk_ipfilingtype_ref", "sprk_ipstage_ref"];

    /// <summary>What differs from <see cref="LinkedReferenceTables"/> in a role file: the reference tables it holds AppendTo on, and their depth.</summary>
    internal static List<string> LinkedReferenceProblems(string roleXml)
    {
        var held = Held(roleXml).Where(p => p.Verb == "AppendTo" && GlobalReferenceTables.Contains(p.Table, StringComparer.OrdinalIgnoreCase)).ToList();
        var problems = held.Where(p => !LinkedReferenceTables.Contains(p.Table, StringComparer.OrdinalIgnoreCase)).Select(p => $"{p.Table} is not one the roles link to").ToList();
        problems.AddRange(held.Where(p => p.Level != "Global").Select(p => $"{p.Table} is held at {p.Level}, expected Global"));
        problems.AddRange(LinkedReferenceTables.Where(t => held.All(p => p.Table != t)).Select(t => $"{t} is missing"));
        return problems;
    }

    [Fact(DisplayName = "IP roles: both role files, Set-IpPartySchema.ps1 and the newest expectations file agree on the reference tables the roles link to (DEF-42)")]
    public void BothRolesLinkToTheSameReferenceTables_InEveryPlaceThatStatesIt()
    {
        Assert.Equal(LinkedReferenceTables, ScriptList(SetIpPartySchemaScript(), "BindAppendToTables")!.OrderBy(t => t, StringComparer.Ordinal));

        var directory = Path.Combine(SourceScan.RepoRoot, "scripts", "provisioning", "role-privilege-expectations");
        var expectations = FeatureRolePrivilegeGuardTests.LoadExpectations(FeatureRolePrivilegeGuardTests.NewestExpectationsFile(directory));
        foreach (var role in IpRoles)
        {
            Assert.Empty(LinkedReferenceProblems(File.ReadAllText(RolePath(role))));
            foreach (var table in LinkedReferenceTables)
                Assert.Contains(expectations[role].Present, p => p.Key.Equals("prvAppendTo" + table, StringComparison.OrdinalIgnoreCase) && p.Value == "Global");
        }
    }

    /// <summary>The columns of the right that are column-secured in every package that grants the closed reason (uac-r2, 2026-12-23; DEF-42).</summary>
    internal static readonly string[] CloseColumns = ["sprk_closedreasonid", "sprk_stageid"];

    /// <summary>The newest SpaarkeMaster published before the IP roles held AppendTo on the closed reason. The source keeps this version until the
    /// next release is cut, so the rule starts with the version bump that would carry the roles to a customer environment.</summary>
    internal static readonly Version LastReleaseBeforeTheGrant = new(1, 5, 0, 0);

    /// <summary>The close columns a package leaves unsecured while it grants AppendTo on the closed reason: a customer environment gets both from the
    /// one import, so the package that carries the roles carries the column security.</summary>
    internal static List<string> ReleaseOrderProblems(string version, IEnumerable<string> roleXmls, string rightEntityXml)
    {
        if (Version.Parse(version) <= LastReleaseBeforeTheGrant || !roleXmls.Any(x => Held(x).Any(p => p.Verb == "AppendTo" && p.Table == "sprk_ipclosedreason_ref")))
            return [];
        var secured = XDocument.Parse(rightEntityXml).Descendants("attribute")
            .Where(a => (string?)a.Element("IsSecured") == "1")
            .Select(a => ((string?)a.Attribute("PhysicalName") ?? "").ToLowerInvariant()).ToHashSet();
        return CloseColumns.Where(c => !secured.Contains(c)).Select(c => $"{c} is not column-secured in the package that grants the closed reason").ToList();
    }

    private static string SolutionSource(params string[] parts) =>
        File.ReadAllText(Path.Combine([SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", .. parts]));

    [Fact(DisplayName = "IP roles: a SpaarkeMaster release that grants the closed reason also secures stage and closed reason on the right (DEF-42)")]
    public void AReleaseThatGrantsTheClosedReason_SecuresStageAndClosedReason()
    {
        var version = XDocument.Parse(SolutionSource("Other", "Solution.xml")).Descendants("Version").First().Value;
        var problems = ReleaseOrderProblems(version, IpRoles.Select(r => File.ReadAllText(RolePath(r))), SolutionSource("Entities", "sprk_ipright", "Entity.xml"));
        Assert.True(problems.Count == 0, string.Join("; ", problems) + ". Carry the column security of DEF-40 in this package (see DEF-42).");

        Assert.Equal(CloseColumns, ScriptList(SetIpPartySchemaScript(), "CloseColumns")!.OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP roles release control: a later version with either column unsecured is reported; secured, ungranted and published ones are not")]
    public void ReleaseOrderControls()
    {
        var role = File.ReadAllText(RolePath("Spaarke IP User"));
        var ungranted = role.Replace("prvAppendTosprk_ipclosedreason_ref", "prvReadsprk_ipclosedreason_ref", StringComparison.Ordinal);
        string Right(int stage, int reason) =>
            $"<Entity><attribute PhysicalName=\"sprk_StageId\"><IsSecured>{stage}</IsSecured></attribute><attribute PhysicalName=\"sprk_ClosedReasonId\"><IsSecured>{reason}</IsSecured></attribute></Entity>";

        Assert.Equal(2, ReleaseOrderProblems("1.5.0.1", [role], Right(0, 0)).Count);
        Assert.StartsWith("sprk_stageid ", Assert.Single(ReleaseOrderProblems("1.5.0.1", [role], Right(0, 1))), StringComparison.Ordinal);
        Assert.StartsWith("sprk_closedreasonid ", Assert.Single(ReleaseOrderProblems("1.6.0.0", [ungranted, role], Right(1, 0))), StringComparison.Ordinal);
        Assert.Equal(2, ReleaseOrderProblems("1.5.0.1", [role], "<Entity />").Count);
        Assert.Empty(ReleaseOrderProblems("1.5.0.1", [role], Right(1, 1)));
        Assert.Empty(ReleaseOrderProblems("1.5.0.1", [ungranted], Right(0, 0)));
        Assert.Empty(ReleaseOrderProblems("1.5.0.0", [role], Right(0, 0)));

        // The real entity file states the column security of both columns in the form this reads.
        var real = XDocument.Parse(SolutionSource("Entities", "sprk_ipright", "Entity.xml")).Descendants("attribute");
        foreach (var column in CloseColumns)
            Assert.NotNull(Assert.Single(real, a => string.Equals((string?)a.Attribute("PhysicalName"), column, StringComparison.OrdinalIgnoreCase)).Element("IsSecured"));
    }

    [Fact(DisplayName = "IP roles link control: a missing, a lowered and an extra AppendTo on a reference table are reported (must fire)")]
    public void LinkedReferenceControlsFire()
    {
        string Mutate(Action<XDocument> change)
        {
            var d = XDocument.Parse(File.ReadAllText(RolePath("Spaarke IP User")));
            change(d);
            return d.ToString();
        }

        XElement Of(XDocument d, string name) => d.Descendants().Single(e => (string?)e.Attribute("name") == name);
        const string Closed = "prvAppendTosprk_ipclosedreason_ref";

        Assert.Equal(["sprk_ipclosedreason_ref is missing"], LinkedReferenceProblems(Mutate(d => Of(d, Closed).Remove())));
        Assert.Equal(["sprk_ipclosedreason_ref is held at Deep, expected Global"], LinkedReferenceProblems(Mutate(d => Of(d, Closed).SetAttributeValue("level", "Deep"))));
        Assert.Equal(["sprk_iplinktype_ref is not one the roles link to"], LinkedReferenceProblems(Mutate(d => Of(d, Closed).AddAfterSelf(
            new XElement("RolePrivilege", new XAttribute("name", "prvAppendTosprk_iplinktype_ref"), new XAttribute("level", "Global"))))));
    }

    [Fact(DisplayName = "IP roles expectations controls: an IP role without the renewal Create or Delete in its absent list is reported (must fire); the newest file is not (must not fire)")]
    public void RenewalExpectationsControlsFireAndStaySilent()
    {
        var directory = Path.Combine(SourceScan.RepoRoot, "scripts", "provisioning", "role-privilege-expectations");
        var real = FeatureRolePrivilegeGuardTests.LoadExpectations(FeatureRolePrivilegeGuardTests.NewestExpectationsFile(directory));
        Assert.Empty(RenewalCreateDeleteNotExpectedAbsent(real));

        var withoutDelete = real.ToDictionary(kv => kv.Key, kv => kv.Key == "Spaarke IP Administrator"
            ? kv.Value with { Absent = kv.Value.Absent.Where(p => !p.Equals("prvDeletesprk_iprenewal", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase) }
            : kv.Value);
        Assert.Equal(["Spaarke IP Administrator: prvDeletesprk_iprenewal"], RenewalCreateDeleteNotExpectedAbsent(withoutDelete));

        var withoutRole = real.Where(kv => kv.Key != "Spaarke IP User").ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal(["Spaarke IP User: prvCreatesprk_iprenewal", "Spaarke IP User: prvDeletesprk_iprenewal"], RenewalCreateDeleteNotExpectedAbsent(withoutRole));
    }

    [Fact(DisplayName = "IP roles renewal guard controls: Create or Delete on sprk_iprenewal, in a role file or in the script's lists, is reported (must fire); Read, Write, Append and AppendTo are not (must not fire)")]
    public void RenewalControlsFireAndStaySilent()
    {
        var real = File.ReadAllText(RolePath("Spaarke IP User"));
        string With(params string[] added)
        {
            var d = XDocument.Parse(real);
            var privileges = d.Descendants().First(e => e.Name.LocalName == "RolePrivileges");
            foreach (var name in added)
                privileges.Add(new XElement("RolePrivilege", new XAttribute("name", name), new XAttribute("level", "Deep")));
            return d.ToString();
        }

        // Must not fire: the real file, and the verbs the roles keep (also on a table that merely shares the prefix).
        Assert.Empty(CreateOrDeleteOnEngineCreatedTables(real));
        Assert.Empty(CreateOrDeleteOnEngineCreatedTables(With(
            "prvReadsprk_iprenewal", "prvWritesprk_iprenewal", "prvAppendsprk_iprenewal", "prvAppendTosprk_iprenewal", "prvCreatesprk_iprightlink")));
        // Must fire: Create and Delete on the renewal table, at any depth, whatever the case.
        Assert.Equal(["prvCreatesprk_iprenewal at Deep"], CreateOrDeleteOnEngineCreatedTables(With("prvCreatesprk_iprenewal")));
        Assert.Equal(["prvDeletesprk_IpRenewal at Deep"], CreateOrDeleteOnEngineCreatedTables(With("prvDeletesprk_IpRenewal")));

        // The script: must not fire on the real text, must fire on each way Create gets back in.
        var script = SetIpPartySchemaScript();
        Assert.Empty(ScriptProblems(script));
        Assert.Equal(["$EngineCreatedVerbs"], ScriptProblems(script.Replace("$EngineCreatedVerbs = @('Read', 'Write', 'Append', 'AppendTo')", "$EngineCreatedVerbs = @('Create', 'Read', 'Write', 'Append', 'AppendTo')"))
            .Select(p => p.Split(' ')[0]));
        Assert.NotEmpty(ScriptProblems(script.Replace("$EngineCreatedVerbs = @('Read', 'Write', 'Append', 'AppendTo')", "$EngineCreatedVerbs = @('Read', 'Write', 'Delete', 'Append', 'AppendTo')")));
        Assert.Contains(ScriptProblems(script.Replace("'sprk_ipdesignitem')", "'sprk_ipdesignitem', 'sprk_iprenewal')")), p => p.Contains("$CoreTables", StringComparison.Ordinal));
        Assert.Contains(ScriptProblems(script.Replace("$EngineCreatedTables = @('sprk_iprenewal')", "$EngineCreatedTables = @()")), p => p.Contains("not in $EngineCreatedTables", StringComparison.Ordinal));
        // Must fire: the list is gone (a rename must not turn the guard into a pass).
        Assert.NotEmpty(ScriptProblems(script.Replace("$EngineCreatedVerbs", "$Renamed")));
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
