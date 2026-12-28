using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>One { table, verb, depth } row of <c>config/billing-admin-role-grants.json</c>; a <c>rateCardGrants</c> row also names the
/// table's schema name.</summary>
internal sealed record BillingAdminGrant(string Table, string Verb, string Depth, string? SchemaName = null)
{
    /// <summary>The privilege name as the role source spells it: <c>prv{Verb}{schemaName}</c>, or <c>prv{Verb}{table}</c> without one.</summary>
    internal string Privilege => $"prv{Verb}{SchemaName ?? Table}";
}

/// <summary>
/// <c>config/billing-admin-role-grants.json</c>, the one source of the "Spaarke Billing Administrator" grants, read the way
/// <c>scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1</c> reads it. <see cref="Parse"/> fails closed: a document that is not
/// JSON, lacks a required field or names an unknown verb or depth throws <see cref="InvalidDataException"/> naming every problem.
/// </summary>
internal sealed record BillingAdminRoleGrants(
    string RoleId,
    string RoleName,
    string RoleDescription,
    IReadOnlyList<(string LogicalName, string SchemaName)> AdminTables,
    IReadOnlyList<(string Verb, string Depth)> AdminVerbs,
    IReadOnlyList<BillingAdminGrant> ProcedureGrants,
    IReadOnlyList<BillingAdminGrant> RateCardGrants,
    string CoreUserRoleName,
    IReadOnlyList<BillingAdminGrant> CoreUserGrants,
    IReadOnlyList<string> StripRoles,
    string StripPrivilegeName,
    string StripSourceDepth,
    IReadOnlyList<string> ProcedureTables,
    string StoredFileTable,
    IReadOnlyList<string> PlatformDefaults)
{
    internal const string FileName = "billing-admin-role-grants.json";

    internal static readonly string[] Verbs = { "Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" };
    internal static readonly string[] Depths = { "Basic", "Local", "Deep", "Global" };

    private static readonly Lazy<BillingAdminRoleGrants> LiveFile = new(() => Parse(LiveJson()));

    /// <summary>The file in this repository.</summary>
    internal static BillingAdminRoleGrants Live => LiveFile.Value;

    internal static string LiveJson() => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", FileName));

    /// <summary>
    /// The role's set beyond the platform defaults: privilege name (the role source's casing: the schema name on the rule and policy
    /// tables and on the rate card tables, the logical name on the Procedure tables) -> depth.
    /// </summary>
    internal IReadOnlyDictionary<string, string> RoleSet
    {
        get
        {
            var set = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (_, schema) in AdminTables)
            {
                foreach (var (verb, depth) in AdminVerbs)
                    set.Add($"prv{verb}{schema}", depth);
            }

            foreach (var g in ProcedureGrants.Concat(RateCardGrants))
                set.Add(g.Privilege, g.Depth);
            return set;
        }
    }

    internal static BillingAdminRoleGrants Parse(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{FileName}: not JSON: {ex.Message}");
        }

        if (root is not JsonObject file)
            throw new InvalidDataException($"{FileName}: the document is not an object");

        var problems = new List<string>();
        string Text(JsonObject? o, string where, string name)
        {
            if (o?[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                return s;
            problems.Add($"required field '{where}{name}' is missing or empty");
            return string.Empty;
        }

        JsonObject? Obj(JsonObject? o, string where, string name)
        {
            if (o?[name] is JsonObject x)
                return x;
            problems.Add($"required field '{where}{name}' is missing or not an object");
            return null;
        }

        List<JsonNode> Rows(JsonObject? o, string where, string name)
        {
            if (o?[name] is JsonArray { Count: > 0 } a && a.All(n => n is not null))
                return a.Select(n => n!).ToList();
            problems.Add($"required field '{where}{name}' is missing, empty or holds a null");
            return [];
        }

        void Check(string where, string verb, string depth)
        {
            if (verb.Length > 0 && !Verbs.Contains(verb, StringComparer.Ordinal))
                problems.Add($"{where} has verb '{verb}', not one of {string.Join(", ", Verbs)}");
            if (depth.Length > 0 && !Depths.Contains(depth, StringComparer.Ordinal))
                problems.Add($"{where} has depth '{depth}', not one of {string.Join(", ", Depths)}");
        }

        List<BillingAdminGrant> Grants(JsonObject? o, string where, string name, bool withSchemaName = false)
        {
            var list = new List<BillingAdminGrant>();
            foreach (var row in Rows(o, where, name))
            {
                var r = row as JsonObject;
                var g = new BillingAdminGrant(Text(r, $"{where}{name}[].", "table"), Text(r, $"{where}{name}[].", "verb"), Text(r, $"{where}{name}[].", "depth"),
                    withSchemaName ? Text(r, $"{where}{name}[].", "schemaName") : null);
                Check($"{where}{name}", g.Verb, g.Depth);
                list.Add(g);
            }

            return list;
        }

        var role = Obj(file, "", "role");
        var roleId = Text(role, "role.", "id");
        if (roleId.Length > 0 && !Guid.TryParse(roleId, out _))
            problems.Add($"role.id '{roleId}' is not a GUID");

        var adminTables = Rows(file, "", "adminTables")
            .Select(n => (Text(n as JsonObject, "adminTables[].", "logicalName"), Text(n as JsonObject, "adminTables[].", "schemaName")))
            .ToList();
        var adminVerbs = Rows(file, "", "adminVerbs")
            .Select(n => (Verb: Text(n as JsonObject, "adminVerbs[].", "verb"), Depth: Text(n as JsonObject, "adminVerbs[].", "depth")))
            .ToList();
        foreach (var (verb, depth) in adminVerbs)
            Check("adminVerbs", verb, depth);

        var procedureGrants = Grants(file, "", "procedureGrants");
        var rateCardGrants = Grants(file, "", "rateCardGrants", withSchemaName: true);
        var coreUser = Obj(file, "", "coreUser");
        var coreUserName = Text(coreUser, "coreUser.", "roleName");
        var coreGrants = Grants(coreUser, "coreUser.", "grants");

        var strip = Obj(file, "", "ruleSetReadStrip");
        var stripRoles = Rows(strip, "ruleSetReadStrip.", "roles").Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty).ToList();
        if (stripRoles.Any(string.IsNullOrWhiteSpace))
            problems.Add("ruleSetReadStrip.roles holds an entry that is not a role name");
        var stripPrivilege = Text(strip, "ruleSetReadStrip.", "privilegeName");
        var stripDepth = Text(strip, "ruleSetReadStrip.", "sourceDepth");
        Check("ruleSetReadStrip", string.Empty, stripDepth);

        var placement = Rows(file, "", "placementCheckTables")
            .Select(n => (Table: Text(n as JsonObject, "placementCheckTables[].", "logicalName"), Kind: Text(n as JsonObject, "placementCheckTables[].", "kind")))
            .ToList();
        var procedureTables = placement.Where(p => p.Kind == "procedure").Select(p => p.Table).ToList();
        var storedFile = placement.Where(p => p.Kind == "storedFile").Select(p => p.Table).ToList();
        if (placement.Count > 0 && procedureTables.Count == 0)
            problems.Add("placementCheckTables names no 'procedure' table");
        if (placement.Count > 0 && storedFile.Count != 1)
            problems.Add($"placementCheckTables must name exactly one 'storedFile' table, names {storedFile.Count}");
        if (procedureTables.Count + storedFile.Count != placement.Count)
            problems.Add("placementCheckTables has a row whose kind is neither 'procedure' nor 'storedFile'");

        var platformDefaults = Rows(file, "", "platformDefaults").Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty).ToList();
        if (platformDefaults.Any(string.IsNullOrWhiteSpace))
            problems.Add("platformDefaults holds an entry that is not a privilege name");

        if (problems.Count > 0)
            throw new InvalidDataException($"{FileName}: " + string.Join("; ", problems));

        return new BillingAdminRoleGrants(
            roleId.ToLowerInvariant(), Text(role, "role.", "name"), Text(role, "role.", "description"),
            adminTables, adminVerbs, procedureGrants, rateCardGrants, coreUserName, coreGrants,
            stripRoles, stripPrivilege, stripDepth, procedureTables, storedFile.Single(), platformDefaults);
    }
}

/// <summary>
/// <c>config/billing-admin-role-grants.json</c> is the ONE source of the "Spaarke Billing Administrator" grants (ebilling-r1 tasks 120
/// and 121), of Spaarke Core User's per-environment O-6 Read and of the D-185 strip, so its readers cannot drift:
/// <list type="bullet">
/// <item><b>The script reads it.</b> <c>scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1</c> names the file and hard-codes no grant:
/// no role-id literal, no <c>@{ Create = 'Basic' … }</c> depth table, no <c>Table = 'sprk_…'</c> row, no grant variable assigned a
/// literal, and no quoted privilege name the file declares (<see cref="ScriptFindings"/>; comments are not scanned).</item>
/// <item><b>The role source matches it.</b> <c>src/dataverse/solutions/SpaarkeMaster/Roles/Spaarke Billing Administrator.xml</c> carries
/// the file's role id, name and description, and exactly the file's set at the file's depths, plus only the platform defaults; the same
/// encoding as <see cref="RuleSetRolePrivilegeGuardTests"/>' exact-set check, which it reuses (<see cref="RoleSourceFindings"/>).</item>
/// <item><b>The O-6 Reads stay out of source.</b> No role file named for the file's Core User role holds any of the file's Core User
/// grants, at any depth (uac-r2 condition 6, option A: they are applied per environment by the script, never by a SpaarkeMaster
/// release import; <see cref="CoreUserSourceFindings"/>).</item>
/// <item><b>The feature matrix agrees.</b> Each row of <see cref="FeatureRolePrivilegeGuardTests.Requirements"/> asking the Billing
/// Administrator for a privilege on a Procedure table names a <c>procedureGrants</c> row at the same depth
/// (<see cref="FeatureRowFindings"/>).</item>
/// <item><b>The rate card tables stay out of <c>adminTables</c></b> (ISS-084, uac-r2 ruling 2026-12-22), whose verbs include Write, Append and
/// AppendTo; they get <c>rateCardGrants</c>, which is Create at Basic only (<see cref="RateCardFindings"/>).</item>
/// </list>
/// <see cref="ProcedureRolePrivilegeGuardTests"/> and <see cref="RuleSetRolePrivilegeGuardTests"/> read their agreed grants from the
/// file too. Enforced by: this guard (the live files give no finding; each seeded bad input gives its finding).
/// Maintenance: change a grant in the file and in the role source XML together; a Procedure grant needs uac-r2's written agreement,
/// cited in the row's <c>reason</c>. A C# provisioning step that applies these grants embeds the file from the repository root (never a
/// copy), as <c>Sprk.Provisioning.ControlPlane.Core.csproj</c> embeds <c>config/secure-record-owner-role.json</c>.
/// </summary>
public class BillingAdminRoleGrantsFileGuardTests
{
    private const string ScriptRelativePath = "scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1";

    private static string RoleSourcePath(string roleName) =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Roles", roleName + ".xml");

    // ---------------------------------------------------------------------------------------------------------------------------
    // The file
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "billing-admin grants file: the live file parses and carries the grants (non-vacuity)")]
    public void TheLiveFileParsesAndCarriesTheGrants()
    {
        var g = BillingAdminRoleGrants.Live;

        Assert.Equal("Spaarke Billing Administrator", g.RoleName);
        Assert.Equal(3, g.AdminTables.Count);
        Assert.Equal(5, g.AdminVerbs.Count);
        Assert.NotEmpty(g.ProcedureGrants);
        Assert.Equal(3, g.RateCardGrants.Count);
        Assert.NotEmpty(g.CoreUserGrants);
        Assert.NotEmpty(g.StripRoles);
        Assert.NotEmpty(g.PlatformDefaults);
        Assert.Equal(g.AdminTables.Count * g.AdminVerbs.Count + g.ProcedureGrants.Count + g.RateCardGrants.Count, g.RoleSet.Count);
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: a document that is not JSON, lacks a field or names an unknown verb or depth is refused")]
    public void ParseRefusesABrokenDocument()
    {
        var good = BillingAdminRoleGrants.LiveJson();
        BillingAdminRoleGrants.Parse(good); // must-not-fire: the live file

        foreach (var (bad, expected) in new[]
        {
            ("{ not json", "not JSON"),
            ("[]", "not an object"),
            (Mutate(good, f => f["role"]!.AsObject().Remove("id")), "role.id"),
            (Mutate(good, f => f["role"]!["id"] = "not-a-guid"), "is not a GUID"),
            (Mutate(good, f => f["procedureGrants"] = new JsonArray()), "procedureGrants"),
            (Mutate(good, f => f.Remove("rateCardGrants")), "rateCardGrants"),
            (Mutate(good, f => f["rateCardGrants"] = new JsonArray()), "rateCardGrants"),
            (Mutate(good, f => f["rateCardGrants"]![2]!.AsObject().Remove("schemaName")), "rateCardGrants[].schemaName"),
            (Mutate(good, f => f["rateCardGrants"]![0]!["depth"] = "Everywhere"), "depth 'Everywhere'"),
            (Mutate(good, f => f.Remove("coreUser")), "coreUser"),
            (Mutate(good, f => f["procedureGrants"]![0]!.AsObject().Remove("depth")), "procedureGrants[].depth"),
            (Mutate(good, f => f["adminVerbs"]![1]!["depth"] = "deep"), "depth 'deep'"),
            (Mutate(good, f => f["coreUser"]!["grants"]![0]!["verb"] = "Reed"), "verb 'Reed'"),
            (Mutate(good, f => f["ruleSetReadStrip"]!.AsObject().Remove("sourceDepth")), "ruleSetReadStrip.sourceDepth"),
            (Mutate(good, f => f["placementCheckTables"]![3]!["kind"] = "procedure"), "exactly one 'storedFile'"),
            (Mutate(good, f => f["placementCheckTables"]![0]!["kind"] = "other"), "neither 'procedure' nor 'storedFile'"),
            (Mutate(good, f => f.Remove("platformDefaults")), "platformDefaults"),
        })
        {
            var ex = Assert.Throws<InvalidDataException>(() => BillingAdminRoleGrants.Parse(bad));
            Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The second key: the agreed grants, hard-coded
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// THE AGREED GRANTS, as config/billing-admin-role-grants.json holds them today, hard-coded so the file is not the only key: every
    /// other check reads its expectations from the file (or from the role source, which a widening edit changes in the same commit), so
    /// without this list a wider grant in the file and the role source would pass every test.
    /// Agreements: ebilling-r1 task 120 (D-76, D-108, D-185 / #2285; owner EB-D-162: Read Deep; uac-r2 review of task 120: the markers
    /// at Basic, never Delete / Assign / Share), task 121 (D-76; uac-r2 e876f5b6ff, clarified ca894866e3: the Procedure grants and Core
    /// User's O-6 Reads; condition 2: the placement tables), task 084f (EB-D-220, uac-r2 agreed 2026-11-12: Read Deep on
    /// sprk_procedureassignment), ISS-084 (uac-r2 ruling 2026-12-22: Create at Basic on the rate card tables), and SECURE-PROJECT-ENVIRONMENT-SETUP.md section 5.4 (the platform defaults).
    /// CHANGING THE FILE REQUIRES CHANGING THIS SNAPSHOT, so every grant change lands in tests/** and runs code-review + adr-check (root
    /// CLAUDE.md section 8) and is reviewed by uac-r2 (a Procedure or Core User grant needs its written agreement, cited in the row).
    /// </summary>
    internal static readonly string[] AgreedSnapshot =
    {
        "role id 810926e0-a97c-44ea-9891-e80dadef73f0",
        "role name Spaarke Billing Administrator",
        "admin table sprk_ruleset (privileges spelled sprk_ruleset)",
        "admin table sprk_policy (privileges spelled sprk_Policy)",
        "admin table sprk_policyversion (privileges spelled sprk_PolicyVersion)",
        "Spaarke Billing Administrator: prvCreatesprk_ruleset at Basic",
        "Spaarke Billing Administrator: prvReadsprk_ruleset at Deep",
        "Spaarke Billing Administrator: prvWritesprk_ruleset at Basic",
        "Spaarke Billing Administrator: prvAppendsprk_ruleset at Basic",
        "Spaarke Billing Administrator: prvAppendTosprk_ruleset at Basic",
        "Spaarke Billing Administrator: prvCreatesprk_Policy at Basic",
        "Spaarke Billing Administrator: prvReadsprk_Policy at Deep",
        "Spaarke Billing Administrator: prvWritesprk_Policy at Basic",
        "Spaarke Billing Administrator: prvAppendsprk_Policy at Basic",
        "Spaarke Billing Administrator: prvAppendTosprk_Policy at Basic",
        "Spaarke Billing Administrator: prvCreatesprk_PolicyVersion at Basic",
        "Spaarke Billing Administrator: prvReadsprk_PolicyVersion at Deep",
        "Spaarke Billing Administrator: prvWritesprk_PolicyVersion at Basic",
        "Spaarke Billing Administrator: prvAppendsprk_PolicyVersion at Basic",
        "Spaarke Billing Administrator: prvAppendTosprk_PolicyVersion at Basic",
        "Spaarke Billing Administrator: prvCreatesprk_procedure at Global",
        "Spaarke Billing Administrator: prvReadsprk_procedure at Global",
        "Spaarke Billing Administrator: prvWritesprk_procedure at Global",
        "Spaarke Billing Administrator: prvReadsprk_procedureversion at Global",
        "Spaarke Billing Administrator: prvReadsprk_procedureassignment at Deep",
        "Spaarke Billing Administrator: prvCreatesprk_ratecard at Basic",
        "Spaarke Billing Administrator: prvCreatesprk_ratecardrate at Basic",
        "Spaarke Billing Administrator: prvCreatesprk_Timekeeper at Basic",
        "core user role Spaarke Core User",
        "Spaarke Core User: prvReadsprk_procedure at Global",
        "Spaarke Core User: prvReadsprk_procedureversion at Global",
        "strip prvReadsprk_ruleset at Deep from Spaarke Core User",
        "strip prvReadsprk_ruleset at Deep from Spaarke Basic User",
        "placement procedure sprk_procedure",
        "placement procedure sprk_procedureversion",
        "placement procedure sprk_procedureassignment",
        "placement storedFile sprk_storedfile",
        "platform default prvReadPluginAssembly",
        "platform default prvReadPluginType",
        "platform default prvReadSdkMessage",
        "platform default prvReadSdkMessageProcessingStep",
        "platform default prvReadSdkMessageProcessingStepImage",
        "platform default prvCreateSharePointData",
        "platform default prvReadSharePointData",
        "platform default prvWriteSharePointData",
        "platform default prvReadSharePointDocument",
    };

    /// <summary>The file's content as snapshot lines (one per grant: role + privilege + depth; plus the role, the tables, the strip,
    /// the placement tables and the platform defaults), in file order, repeats kept.</summary>
    internal static List<string> SnapshotLines(BillingAdminRoleGrants g)
    {
        var lines = new List<string> { $"role id {g.RoleId}", $"role name {g.RoleName}" };
        lines.AddRange(g.AdminTables.Select(t => $"admin table {t.LogicalName} (privileges spelled {t.SchemaName})"));
        foreach (var (_, schema) in g.AdminTables)
            lines.AddRange(g.AdminVerbs.Select(v => $"{g.RoleName}: prv{v.Verb}{schema} at {v.Depth}"));
        lines.AddRange(g.ProcedureGrants.Concat(g.RateCardGrants).Select(p => $"{g.RoleName}: {p.Privilege} at {p.Depth}"));
        lines.Add($"core user role {g.CoreUserRoleName}");
        lines.AddRange(g.CoreUserGrants.Select(c => $"{g.CoreUserRoleName}: {c.Privilege} at {c.Depth}"));
        lines.AddRange(g.StripRoles.Select(r => $"strip {g.StripPrivilegeName} at {g.StripSourceDepth} from {r}"));
        lines.AddRange(g.ProcedureTables.Select(t => $"placement procedure {t}"));
        lines.Add($"placement storedFile {g.StoredFileTable}");
        lines.AddRange(g.PlatformDefaults.Select(p => $"platform default {p}"));
        return lines;
    }

    /// <summary>Every way the file differs from <see cref="AgreedSnapshot"/>: a line beyond it, a line missing, a line repeated.</summary>
    internal static List<string> SnapshotFindings(BillingAdminRoleGrants g)
    {
        var lines = SnapshotLines(g);
        return lines.Where(l => !AgreedSnapshot.Contains(l, StringComparer.Ordinal)).Select(l => $"not in the agreed snapshot: {l}")
            .Concat(AgreedSnapshot.Where(a => !lines.Contains(a, StringComparer.Ordinal)).Select(a => $"missing from the file: {a}"))
            .Concat(lines.GroupBy(l => l, StringComparer.Ordinal).Where(x => x.Count() > 1).Select(x => $"repeated in the file: {x.Key}"))
            .ToList();
    }

    [Fact(DisplayName = "billing-admin grants file: the file holds exactly the agreed snapshot (the second key)")]
    public void TheFileHoldsExactlyTheAgreedSnapshot()
    {
        var findings = SnapshotFindings(BillingAdminRoleGrants.Live);

        Assert.True(findings.Count == 0,
            $"config/{BillingAdminRoleGrants.FileName} differs from BillingAdminRoleGrantsFileGuardTests.AgreedSnapshot. A grant change needs "
            + "its agreement (see the snapshot's comment) and a change to the snapshot in the same commit:\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: a widened, narrowed, renamed or repeated grant is reported against the snapshot")]
    public void SnapshotFindingsFireOnEveryChange()
    {
        var good = BillingAdminRoleGrants.LiveJson();
        Assert.Empty(SnapshotFindings(BillingAdminRoleGrants.Parse(good))); // must-not-fire: the live file

        JsonObject GrantJson(string table, string verb, string depth) => new() { ["table"] = table, ["verb"] = verb, ["depth"] = depth, ["reason"] = "seeded" };
        foreach (var (change, expected) in new (Action<JsonObject>, string)[]
        {
            (f => f["role"]!["id"] = "00000000-0000-0000-0000-000000000001", "not in the agreed snapshot: role id 00000000-0000-0000-0000-000000000001"),
            (f => f["role"]!["name"] = "Spaarke Billing Admin", "missing from the file: role name Spaarke Billing Administrator"),
            (f => f["adminVerbs"]![0]!["depth"] = "Global", "not in the agreed snapshot: Spaarke Billing Administrator: prvCreatesprk_ruleset at Global"),
            (f => ((JsonArray)f["adminVerbs"]!).Add(new JsonObject { ["verb"] = "Delete", ["depth"] = "Basic", ["reason"] = "seeded" }), "not in the agreed snapshot: Spaarke Billing Administrator: prvDeletesprk_Policy at Basic"),
            (f => f["adminTables"]![1]!["schemaName"] = "sprk_policy", "missing from the file: admin table sprk_policy (privileges spelled sprk_Policy)"),
            (f => ((JsonArray)f["procedureGrants"]!).Add(GrantJson("sprk_procedureversion", "Append", "Global")), "not in the agreed snapshot: Spaarke Billing Administrator: prvAppendsprk_procedureversion at Global"),
            (f => f["procedureGrants"]![4]!["depth"] = "Global", "not in the agreed snapshot: Spaarke Billing Administrator: prvReadsprk_procedureassignment at Global"),
            (f => f["rateCardGrants"]![0]!["verb"] = "Write", "not in the agreed snapshot: Spaarke Billing Administrator: prvWritesprk_ratecard at Basic"),
            (f => f["rateCardGrants"]![2]!["depth"] = "Deep", "not in the agreed snapshot: Spaarke Billing Administrator: prvCreatesprk_Timekeeper at Deep"),
            (f => f["rateCardGrants"]![2]!["schemaName"] = "sprk_timekeeper", "missing from the file: Spaarke Billing Administrator: prvCreatesprk_Timekeeper at Basic"),
            (f => ((JsonArray)f["rateCardGrants"]!).RemoveAt(1), "missing from the file: Spaarke Billing Administrator: prvCreatesprk_ratecardrate at Basic"),
            (f => ((JsonArray)f["coreUser"]!["grants"]!).Add(GrantJson("sprk_procedure", "Write", "Global")), "not in the agreed snapshot: Spaarke Core User: prvWritesprk_procedure at Global"),
            (f => f["coreUser"]!["roleName"] = "Spaarke Basic User", "not in the agreed snapshot: core user role Spaarke Basic User"),
            (f => ((JsonArray)f["procedureGrants"]!).Add(GrantJson("sprk_procedure", "Read", "Global")), "repeated in the file: Spaarke Billing Administrator: prvReadsprk_procedure at Global"),
            (f => ((JsonArray)f["ruleSetReadStrip"]!["roles"]!).RemoveAt(1), "missing from the file: strip prvReadsprk_ruleset at Deep from Spaarke Basic User"),
            (f => ((JsonArray)f["placementCheckTables"]!).RemoveAt(2), "missing from the file: placement procedure sprk_procedureassignment"),
            (f => ((JsonArray)f["platformDefaults"]!).Add("prvReadsprk_storedfile"), "not in the agreed snapshot: platform default prvReadsprk_storedfile"),
        })
        {
            var findings = SnapshotFindings(BillingAdminRoleGrants.Parse(Mutate(good, change)));
            Assert.True(findings.Contains(expected, StringComparer.Ordinal),
                $"Expected the finding '{expected}'; got:\n  " + string.Join("\n  ", findings));
        }
    }

    /// <summary>The Billing Administrator never holds Delete, Assign or Share on the admin tables (uac-r2 review of #3925).
    /// Stated on its own so the rule does not rest on the snapshot alone: the script derives its "never" check from what
    /// <c>adminVerbs</c> leaves out, so a verb added there would otherwise pass the script's own check.</summary>
    private static readonly string[] AdminNeverVerbs = ["Delete", "Assign", "Share"];

    private static List<string> AdminNeverVerbFindings(BillingAdminRoleGrants g) =>
        g.AdminVerbs
            .Where(v => AdminNeverVerbs.Contains(v.Verb, StringComparer.OrdinalIgnoreCase))
            .Select(v => $"adminVerbs names {v.Verb} at {v.Depth}: the Billing Administrator never holds Delete, Assign or Share on the admin tables")
            .ToList();

    [Fact(DisplayName = "billing-admin grants file: adminVerbs never names Delete, Assign or Share")]
    public void AdminVerbsNeverNameDeleteAssignOrShare()
    {
        var findings = AdminNeverVerbFindings(BillingAdminRoleGrants.Live);
        Assert.True(findings.Count == 0, string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: Delete, Assign or Share in adminVerbs is reported at any depth")]
    public void AdminNeverVerbFindingsFire()
    {
        var good = BillingAdminRoleGrants.LiveJson();
        Assert.Empty(AdminNeverVerbFindings(BillingAdminRoleGrants.Parse(good))); // must-not-fire: the live file

        foreach (var (verb, depth) in new[] { ("Delete", "Basic"), ("Assign", "Deep"), ("Share", "Global") })
        {
            var widened = BillingAdminRoleGrants.Parse(Mutate(good,
                f => ((JsonArray)f["adminVerbs"]!).Add(new JsonObject { ["verb"] = verb, ["depth"] = depth, ["reason"] = "seeded" })));
            var findings = AdminNeverVerbFindings(widened);
            Assert.True(findings.Count == 1 && findings[0].StartsWith($"adminVerbs names {verb} at {depth}", StringComparison.Ordinal),
                $"Expected one finding for {verb}; got:\n  " + string.Join("\n  ", findings));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The rate card tables (ISS-084)
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>What the file gives on the rate card tables beyond the ruling, hard-coded so the rule does not rest on the snapshot alone:
    /// one of the tables in <c>adminTables</c> (which would give it every <c>adminVerbs</c> verb), in <c>procedureGrants</c> or
    /// <c>coreUser.grants</c>, or a <c>rateCardGrants</c> row that is not Create at Basic on one of the three tables.</summary>
    internal static List<string> RateCardFindings(BillingAdminRoleGrants g)
    {
        static bool IsRateCardTable(string table) => RateCardRolePrivilegeGuardTests.Tables.Contains(table, StringComparer.OrdinalIgnoreCase);

        return g.AdminTables.Where(t => IsRateCardTable(t.LogicalName) || IsRateCardTable(t.SchemaName))
                .Select(t => $"adminTables names {t.LogicalName}: adminVerbs would give it Write, Append and AppendTo")
            .Concat(g.ProcedureGrants.Where(p => IsRateCardTable(p.Table)).Select(p => $"procedureGrants names {p.Table}"))
            .Concat(g.CoreUserGrants.Where(p => IsRateCardTable(p.Table)).Select(p => $"coreUser.grants names {p.Table}"))
            .Concat(g.RateCardGrants.Where(r => r.Verb != "Create" || r.Depth != "Basic" || !IsRateCardTable(r.Table)
                    || !string.Equals(r.Table, r.SchemaName, StringComparison.OrdinalIgnoreCase))
                .Select(r => $"rateCardGrants gives {r.Privilege} at {r.Depth}: only Create at Basic on the three rate card tables is agreed"))
            .ToList();
    }

    [Fact(DisplayName = "ISS-084: the rate card tables are never adminTables, and rateCardGrants is Create at Basic only")]
    public void TheRateCardTablesGetOnlyCreateAtBasic()
    {
        var findings = RateCardFindings(BillingAdminRoleGrants.Live);
        Assert.True(findings.Count == 0,
            $"config/{BillingAdminRoleGrants.FileName} gives the Billing Administrator more than Create at Basic on a rate card table. At Basic, "
            + "Write reaches imported rows owned by the administrator's default team, so a card could be published past the checks (uac-r2 ruling "
            + "2026-12-22):\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "ISS-084 must-fire: a rate card table in adminTables or another list, and any rateCardGrants verb or depth but Create at Basic, is reported")]
    public void RateCardFindingsFireOnEveryWiderGrant()
    {
        var good = BillingAdminRoleGrants.LiveJson();
        Assert.Empty(RateCardFindings(BillingAdminRoleGrants.Parse(good))); // must-not-fire: the live file

        List<string> With(Action<JsonObject> change) => RateCardFindings(BillingAdminRoleGrants.Parse(Mutate(good, change)));
        foreach (var table in RateCardRolePrivilegeGuardTests.Tables)
        {
            Assert.StartsWith($"adminTables names {table}", Assert.Single(With(f => ((JsonArray)f["adminTables"]!).Add(
                new JsonObject { ["logicalName"] = table, ["schemaName"] = table, ["reason"] = "seeded" }))), StringComparison.Ordinal);
            JsonObject Row() => new() { ["table"] = table, ["verb"] = "Read", ["depth"] = "Basic", ["reason"] = "seeded" };
            Assert.Single(With(f => ((JsonArray)f["procedureGrants"]!).Add(Row())));
            Assert.Single(With(f => ((JsonArray)f["coreUser"]!["grants"]!).Add(Row())));
        }

        foreach (var verb in BillingAdminRoleGrants.Verbs.Where(v => v != "Create"))
            Assert.Single(With(f => f["rateCardGrants"]![0]!["verb"] = verb));
        foreach (var depth in BillingAdminRoleGrants.Depths.Where(d => d != "Basic"))
            Assert.Single(With(f => f["rateCardGrants"]![2]!["depth"] = depth));
        Assert.Single(With(f => f["rateCardGrants"]![1]!["schemaName"] = "sprk_ruleset"));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The script reads the file
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "billing-admin grants file: the script reads the file and hard-codes no grant")]
    public void TheScriptReadsTheFileAndHardCodesNoGrant()
    {
        var script = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, ScriptRelativePath));

        Assert.Contains($"'config' '{BillingAdminRoleGrants.FileName}'", script, StringComparison.Ordinal);
        Assert.Contains("ConvertFrom-Json", script, StringComparison.Ordinal);
        var findings = ScriptFindings(script, BillingAdminRoleGrants.Live);
        Assert.True(findings.Count == 0,
            $"{ScriptRelativePath} hard-codes grant data that config/{BillingAdminRoleGrants.FileName} declares. Read it from the file "
            + "(the loading block near the top of the script) instead:\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: each hard-coded grant shape the old script used is reported; the same text in a comment is not")]
    public void ScriptFindingsFireOnTheOldHardCodedShapes()
    {
        var g = BillingAdminRoleGrants.Live;
        // Lines of the script before the grants moved to the file.
        foreach (var (seed, expected) in new[]
        {
            ("$RoleId = '810926e0-a97c-44ea-9891-e80dadef73f0'", "assigned a literal"),
            ("$byId = Get-DvOrNull \"roles(810926E0-A97C-44EA-9891-E80DADEF73F0)\"", "the role id"),
            ("$RoleName = 'Spaarke Billing Administrator'", "assigned a literal"),
            ("$AdminTables = [ordered]@{ sprk_ruleset = 'sprk_ruleset'; sprk_policy = 'sprk_Policy' }", "assigned a literal"),
            ("$x = @{ sprk_policyversion = 'sprk_PolicyVersion' }", "table map"),
            ("$AdminVerbs = 'Create', 'Read', 'Write', 'Append', 'AppendTo'", "assigned a literal"),
            ("$AdminDepth = @{ Create = 'Basic'; Read = 'Deep'; Write = 'Basic' }", "assigned a literal"),
            ("$depths = @{ Create = 'Basic'; Read = 'Deep'; Write = 'Basic' }", "depth table"),
            ("$ProcedureTables = 'sprk_procedure', 'sprk_procedureversion', 'sprk_procedureassignment'", "assigned a literal"),
            ("$StripPrivilegeName = 'prvReadsprk_ruleset'", "assigned a literal"),
            ("$StripSourceDepth = 'Deep'", "assigned a literal"),
            ("$AdminProcedureGrants = @(\r\n    [pscustomobject]@{ Table = 'sprk_procedure'; Verb = 'Create'; Depth = 'Global' }", "assigned a literal"),
            ("    [pscustomobject]@{ Table = 'sprk_procedureversion'; Verb = 'Read'; Depth = 'Global' },", "grant row"),
            ("$p = Get-Privilege 'prvReadPluginAssembly'", "privilege name"),
            ("if ($name -eq \"prvCreatesprk_procedure\") { }", "privilege name"),
            // In-place widening of the grant variables, a depth literal, and a privilege name the file does not declare.
            ("$AdminVerbs += 'Delete'", "appended a literal"),
            ("$RateCardTables = 'sprk_ratecard', 'sprk_timekeeper'", "assigned a literal"),
            ("$RateCardTables['sprk_timekeeper'] = 'sprk_Timekeeper'", "entry set to a literal"),
            ("Write-Host \"granting prvWritesprk_ratecard\"", "privilege name literal prvWritesprk_ratecard"),
            ("$wanted += [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $g.Depth; Note = 'x' }", "appended a literal"),
            ("$AdminDepth['Write'] = 'Global'", "entry set to a literal"),
            ("$AdminDepth.Write = 'Global'", "entry set to a literal"),
            ("$ProcedureTables.Add('sprk_storedfile')", "entry set to a literal"),
            ("    [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = 'Global' }", "a depth literal"),
            ("$p = $privs[$t]['prvDeletesprk_procedure']", "privilege name literal prvDeletesprk_procedure"),
            ("'prvDeletesprk_procedure'", "privilege name literal prvDeletesprk_procedure"),
            ("Write-Host \"granting prvAppendTosprk_procedureversion\"", "privilege name literal prvAppendTosprk_procedureversion"),
        })
        {
            var findings = ScriptFindings(seed, g);
            // One finding per line: the multi-line seed gives one for its first line (the assignment) and one per grant row.
            var lines = seed.Split('\n').Length;
            Assert.True(findings.Count == lines && findings[0].Contains(expected, StringComparison.Ordinal),
                $"Seed `{seed}` should give {lines} finding(s), the first containing '{expected}'; it gave:\n  " + string.Join("\n  ", findings));
        }

        // must-not-fire: the same text in a comment, the loading block's empty initialisers, and a longer privilege name
        Assert.Empty(ScriptFindings("# $RoleId = '810926e0-a97c-44ea-9891-e80dadef73f0'\n<#\n $AdminDepth = @{ Create = 'Basic' }\n 'prvReadsprk_ruleset'\n#>", g));
        Assert.Empty(ScriptFindings("$AdminVerbs = @()\n$AdminDepth = @{}\n$AdminTables = [ordered]@{}\n$ProcedureTables = @(foreach ($p in $rows) { $p })", g));
        Assert.Empty(ScriptFindings("$p = 'prvReadPluginAssemblyx'; Write-Host \"Read Global on sprk_procedure\"", g));
        // must-not-fire: the script's own file-driven lines (values read from the file, appended or set from variables)
        Assert.Empty(ScriptFindings(
            "$AdminVerbs += $v; $AdminDepth[$v] = $d\n"
            + "foreach ($t in @(Get-GrantsValue $Grants 'adminTables')) { $AdminTables[[string](Get-GrantsValue $t 'logicalName')] = [string](Get-GrantsValue $t 'schemaName') }\n"
            + "$wanted += [pscustomobject]@{ Name = $p.Name; Id = $p.Id; Depth = $g.Depth }\n"
            + "$procedureAllowedIds += $p.Id\n"
            + "[pscustomobject]@{ Table = $t; Verb = $v; Depth = $d }\n"
            + "$p = @($r.value | Where-Object { $_.name -ceq \"prv$v$($info.Schema)\" })\n"
            + "if (-not $p) { throw \"Privilege prv$($g.Verb)$($g.Table) not found.\" }\n"
            + "$lowerReads = @($wanted | Where-Object { $_.Name -clike 'prvRead*' -and $_.Depth -ne 'Global' })", g));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The role source matches the file
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "billing-admin grants file: the Billing Administrator role source carries the file's id, name, description and exact set")]
    public void TheRoleSourceMatchesTheFile()
    {
        var g = BillingAdminRoleGrants.Live;
        var path = RoleSourcePath(g.RoleName);
        Assert.True(File.Exists(path), $"The role source {path} is missing.");

        var findings = RoleSourceFindings(g, File.ReadAllText(path));

        Assert.True(findings.Count == 0,
            $"src/dataverse/solutions/SpaarkeMaster/Roles/{g.RoleName}.xml and config/{BillingAdminRoleGrants.FileName} disagree. Change "
            + "both together (a Procedure grant needs uac-r2's written agreement):\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: a role source that differs from the file in id, name, description, depth or set is reported")]
    public void RoleSourceFindingsFireOnEveryDifference()
    {
        var g = BillingAdminRoleGrants.Live;
        var xml = File.ReadAllText(RoleSourcePath(g.RoleName));
        Assert.Empty(RoleSourceFindings(g, xml)); // must-not-fire: the live pair

        var doc = XDocument.Parse(xml);
        Assert.Contains("role id", Assert.Single(RoleSourceFindings(g, With(doc, d => d.Root!.SetAttributeValue("id", "{00000000-0000-0000-0000-000000000001}")))), StringComparison.Ordinal);
        Assert.Contains("role name", Assert.Single(RoleSourceFindings(g, With(doc, d => d.Root!.SetAttributeValue("name", "Spaarke Billing Admin")))), StringComparison.Ordinal);
        Assert.Contains("description", Assert.Single(RoleSourceFindings(g, With(doc, d => Element(d, "Description").Value += "."))), StringComparison.Ordinal);

        foreach (var (privilege, depth) in g.RoleSet)
        {
            var other = depth == "Global" ? "Deep" : "Global";
            Assert.Equal($"missing or at another depth: {privilege} at {depth} (held at {other})",
                Assert.Single(RoleSourceFindings(g, With(doc, d => Privilege(d, privilege).SetAttributeValue("level", other)))));
            Assert.Equal($"missing or at another depth: {privilege} at {depth}",
                Assert.Single(RoleSourceFindings(g, With(doc, d => Privilege(d, privilege).Remove()))));
        }

        Assert.Equal("not allowed: prvDeletesprk_ruleset (Basic)", Assert.Single(RoleSourceFindings(g, With(doc, d =>
            Element(d, "RolePrivileges").Add(new XElement("RolePrivilege", new XAttribute("name", "prvDeletesprk_ruleset"), new XAttribute("level", "Basic")))))));

        // must-fire from the file side: a file whose grant differs from the role source
        var raised = BillingAdminRoleGrants.Parse(Mutate(BillingAdminRoleGrants.LiveJson(), f => f["adminVerbs"]![0]!["depth"] = "Global"));
        var raisedFindings = RoleSourceFindings(raised, xml); // Create at Global on the three tables, which the source holds at Basic
        Assert.Equal(raised.AdminTables.Count, raisedFindings.Count);
        Assert.All(raisedFindings, f => Assert.Matches(@"^missing or at another depth: prvCreate\w+ at Global \(held at Basic\)$", f));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The O-6 Reads stay out of source
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "billing-admin grants file: no Core User role file holds the per-environment O-6 grants")]
    public void TheCoreUserRoleSourceHoldsNoO6Grant()
    {
        var g = BillingAdminRoleGrants.Live;
        var roles = ProcedureRolePrivilegeGuardTests.RoleFiles(Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions"))
            .Select(File.ReadAllText)
            .Where(xml => (string?)XDocument.Parse(xml).Root?.Attribute("name") == g.CoreUserRoleName)
            .ToList();
        Assert.NotEmpty(roles); // non-vacuity: the Core User role file is scanned

        var findings = roles.SelectMany(xml => CoreUserSourceFindings(g, xml)).ToList();

        Assert.True(findings.Count == 0,
            $"A {g.CoreUserRoleName} role file holds an O-6 grant. It is applied per environment by {ScriptRelativePath} only, behind its "
            + "placement checks (uac-r2 condition 6, option A): a role file ships with every SpaarkeMaster release import. Remove it:\n  "
            + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: an O-6 grant in a Core User role file is reported at any depth and casing; other roles and look-alikes are not")]
    public void CoreUserSourceFindingsFireOnAnO6Grant()
    {
        var g = BillingAdminRoleGrants.Live;
        foreach (var grant in g.CoreUserGrants)
        {
            foreach (var depth in BillingAdminRoleGrants.Depths)
            {
                Assert.Single(CoreUserSourceFindings(g, Role(g.CoreUserRoleName, (grant.Privilege, depth))));
            }

            Assert.Single(CoreUserSourceFindings(g, Role(g.CoreUserRoleName, (grant.Privilege.ToUpperInvariant(), grant.Depth))));
            Assert.Empty(CoreUserSourceFindings(g, Role(g.RoleName, (grant.Privilege, grant.Depth)))); // another role: not this rule
            Assert.Empty(CoreUserSourceFindings(g, Role(g.CoreUserRoleName, (grant.Privilege + "x", grant.Depth))));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The feature matrix agrees
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "billing-admin grants file: the feature matrix's Billing Administrator rows on the Procedure tables match the file")]
    public void TheFeatureMatrixProcedureRowsMatchTheFile()
    {
        var g = BillingAdminRoleGrants.Live;
        var rows = FeatureRolePrivilegeGuardTests.Requirements.Where(r => IsBillingAdminProcedureRow(g, r)).ToList();
        Assert.NotEmpty(rows); // non-vacuity: the matrix still asks the Billing Administrator for Procedure privileges

        var findings = FeatureRowFindings(g, FeatureRolePrivilegeGuardTests.Requirements);

        Assert.True(findings.Count == 0,
            $"A FeatureRolePrivilegeGuardTests row on a Procedure table differs from config/{BillingAdminRoleGrants.FileName} "
            + "procedureGrants. Change the row and the file together:\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "billing-admin grants file must-fire: a feature row at another depth or for an ungranted privilege is reported; other roles and tables are not")]
    public void FeatureRowFindingsFireOnADifferentRow()
    {
        var g = BillingAdminRoleGrants.Live;
        var grant = g.ProcedureGrants[0];
        var other = grant.Depth == "Global" ? "Deep" : "Global";

        Assert.Empty(FeatureRowFindings(g, [Row([g.RoleName], grant.Privilege, grant.Depth)]));
        Assert.Single(FeatureRowFindings(g, [Row([g.RoleName], grant.Privilege, other)]));
        Assert.Single(FeatureRowFindings(g, [Row([g.RoleName], $"prvDelete{grant.Table}", "Global")]));
        Assert.Single(FeatureRowFindings(g, [Row(["Spaarke Core User", g.RoleName], grant.Privilege, other)]));
        Assert.Empty(FeatureRowFindings(g, [Row(["Spaarke Core User"], grant.Privilege, other)]));
        Assert.Empty(FeatureRowFindings(g, [Row([g.RoleName], "prvWritesprk_ruleset", "Global")]));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Detectors
    // ---------------------------------------------------------------------------------------------------------------------------

    private static readonly Regex BlockComment = new(@"<#.*?#>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex LineComment = new(@"^\s*#.*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex DepthTable = new(
        @"@\{\s*(Create|Read|Write|Delete|Append|AppendTo|Assign|Share)\s*=\s*['""](Basic|Local|Deep|Global)['""]", RegexOptions.CultureInvariant);

    private static readonly Regex TableMap = new(@"@\{\s*sprk_\w+\s*=\s*['""]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GrantRow = new(@"\bTable\s*=\s*['""]sprk_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The script's grant, verb and depth variables: those the loading block fills from the file, and those the steps build from
    /// them (<c>$wanted</c>, <c>$coreWanted</c>, <c>$procedureAllowedIds</c>: what the role and Core User are given).</summary>
    private const string GrantVariables =
        @"RoleId|RoleName|RoleDescription|AdminTables|AdminVerbs|AdminDepth|AdminProcedureGrants|CoreUserName|CoreProcedureGrants|StripRoles|"
        + @"StripPrivilegeName|StripSourceDepth|ProcedureTables|StoredFileTable|PlatformDefaults|wanted|coreWanted|procedureAllowedIds|"
        + @"AdminRateCardGrants|RateCardTables|rateCardAllowedIds";

    /// <summary>A grant variable assigned a literal: a quoted string, a non-empty hashtable, or an array of objects.</summary>
    private static readonly Regex GrantVariableLiteral = new(
        @"\$(" + GrantVariables + @")\s*=\s*(\[ordered\]\s*)?(['""]|@\{\s*[^\s}]|@\(\s*\[pscustomobject\])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A grant variable widened in place with a literal: <c>+=</c> whose right-hand side (to the end of the line) holds a quoted
    /// string. Narrowed to a literal right-hand side because the loading block and the steps append values read from the file
    /// (<c>$AdminVerbs += $v</c>, <c>$wanted += [pscustomobject]@{ … Depth = $g.Depth }</c>, <c>$procedureAllowedIds += $p.Id</c>).</summary>
    private static readonly Regex GrantVariableAppend = new(
        @"\$(" + GrantVariables + @")\s*\+=[^\n]*?['""]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A grant variable's entry set to a literal: an indexer or property assignment whose right-hand side starts with a quoted
    /// string (<c>$AdminDepth['Write'] = 'Global'</c>, <c>$AdminDepth.Write = 'Global'</c>), or <c>.Add('…')</c>. Narrowed to a quoted
    /// right-hand side because the loading block sets entries from the file (<c>$AdminDepth[$v] = $d</c>,
    /// <c>$AdminTables[[string](…)] = [string](…)</c>).</summary>
    private static readonly Regex GrantVariableEntry = new(
        @"\$(" + GrantVariables + @")(\[[^\n]*?\]|\.\w+)\s*=(?!=)\s*['""]|\$(" + GrantVariables + @")\.Add\(\s*['""]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A depth literal in a hashtable or object: <c>Depth = 'Global'</c>. The script's depths come from the file (<c>$g.Depth</c>,
    /// <c>$AdminDepth[$v]</c>, <c>$_.Depth</c>).</summary>
    private static readonly Regex DepthLiteral = new(@"Depth\s*=\s*['""]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex QuotedPrivilege = new(@"['""](prv\w+)['""]", RegexOptions.CultureInvariant);

    /// <summary>A Spaarke-table privilege name written out anywhere in the code (quoted alone or inside a message), declared in the file
    /// or not: the script spells them only from the file (<c>"prv$v$($info.Schema)"</c>, <c>prv$($g.Verb)$($g.Table)</c>).</summary>
    private static readonly Regex SpaarkePrivilegeLiteral = new(
        @"(?<![\w$])prv(Create|Read|Write|Delete|AppendTo|Append|Assign|Share)sprk_\w+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The grant data <paramref name="script"/> hard-codes instead of reading the file, one finding per line; comments are skipped.</summary>
    internal static List<string> ScriptFindings(string script, BillingAdminRoleGrants g)
    {
        var code = LineComment.Replace(BlockComment.Replace(script, string.Empty), string.Empty);
        var declared = g.RoleSet.Keys.Concat(g.CoreUserGrants.Select(c => c.Privilege)).Concat(g.PlatformDefaults).Append(g.StripPrivilegeName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var findings = new List<string>();
        void Add(Match m, string what)
        {
            var line = code[..m.Index].Count(c => c == '\n') + 1;
            var text = code.Split('\n')[line - 1].Trim();
            var finding = $"line {line} (of the comment-stripped script): {what}: {text}";
            if (!findings.Any(f => f.StartsWith($"line {line} ", StringComparison.Ordinal)))
                findings.Add(finding);
        }

        foreach (Match m in GrantVariableLiteral.Matches(code)) Add(m, $"${m.Groups[1].Value} is assigned a literal");
        foreach (Match m in DepthTable.Matches(code)) Add(m, "a verb -> depth table");
        foreach (Match m in TableMap.Matches(code)) Add(m, "a table map");
        foreach (Match m in GrantRow.Matches(code)) Add(m, "a grant row");
        var id = code.IndexOf(g.RoleId, StringComparison.OrdinalIgnoreCase);
        if (id >= 0) Add(MatchAt(code, id), "the role id");
        foreach (Match m in QuotedPrivilege.Matches(code))
        {
            if (declared.Contains(m.Groups[1].Value)) Add(m, $"the privilege name {m.Groups[1].Value}");
        }

        foreach (Match m in GrantVariableAppend.Matches(code)) Add(m, $"${m.Groups[1].Value} is appended a literal (+=)");
        foreach (Match m in GrantVariableEntry.Matches(code)) Add(m, $"${(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value)} has an entry set to a literal");
        foreach (Match m in DepthLiteral.Matches(code)) Add(m, "a depth literal");
        foreach (Match m in SpaarkePrivilegeLiteral.Matches(code)) Add(m, $"the privilege name literal {m.Value}");

        return findings;
    }

    private static Match MatchAt(string text, int index) => new Regex(@"\G.", RegexOptions.Singleline).Match(text, index);

    /// <summary>Every way the role source differs from the file: id, name, description, and the exact set (the encoding of
    /// <see cref="RuleSetRolePrivilegeGuardTests"/>' exact-set check: "missing or at another depth: …" and "not allowed: …").</summary>
    internal static List<string> RoleSourceFindings(BillingAdminRoleGrants g, string roleXml)
    {
        var doc = XDocument.Parse(roleXml);
        var findings = new List<string>();
        var id = ((string?)doc.Root?.Attribute("id") ?? string.Empty).Trim('{', '}');
        if (!string.Equals(id, g.RoleId, StringComparison.OrdinalIgnoreCase))
            findings.Add($"role id: the source has '{id}', the file '{g.RoleId}'");
        var name = (string?)doc.Root?.Attribute("name") ?? string.Empty;
        if (name != g.RoleName)
            findings.Add($"role name: the source has '{name}', the file '{g.RoleName}'");
        var description = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Description")?.Value ?? string.Empty;
        if (description != g.RoleDescription)
            findings.Add("description: the source's Description differs from the file's role.description");

        var (missing, extra) = RuleSetRolePrivilegeGuardTests.ExactSetFindings(roleXml, g.RoleSet, g.PlatformDefaults);
        findings.AddRange(missing.Select(m => $"missing or at another depth: {m}"));
        findings.AddRange(extra.Select(e => $"not allowed: {e}"));
        return findings;
    }

    /// <summary>The file's Core User (O-6) grants a role definition named for the Core User role holds, any depth, any casing.</summary>
    internal static List<string> CoreUserSourceFindings(BillingAdminRoleGrants g, string roleXml)
    {
        var doc = XDocument.Parse(roleXml);
        var roleName = (string?)doc.Root?.Attribute("name") ?? string.Empty;
        if (roleName != g.CoreUserRoleName)
            return [];

        return doc.Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .Where(p => g.CoreUserGrants.Any(c => string.Equals(c.Privilege, p.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(p => $"{roleName}: {p.Name} ({p.Level}) — an O-6 grant, applied per environment only")
            .ToList();
    }

    private static bool IsBillingAdminProcedureRow(BillingAdminRoleGrants g, FeatureRolePrivilegeGuardTests.Requirement r) =>
        r.Roles.Contains(g.RoleName, StringComparer.Ordinal)
        && g.ProcedureTables.Any(t => Regex.IsMatch(r.Privilege, $"^prv({string.Join('|', BillingAdminRoleGrants.Verbs)}){Regex.Escape(t)}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    /// <summary>Each feature row asking the Billing Administrator for a privilege on a Procedure table that is not a file
    /// <c>procedureGrants</c> row at the same depth.</summary>
    internal static List<string> FeatureRowFindings(BillingAdminRoleGrants g, IEnumerable<FeatureRolePrivilegeGuardTests.Requirement> rows) =>
        rows.Where(r => IsBillingAdminProcedureRow(g, r))
            .Where(r => !g.ProcedureGrants.Any(p => string.Equals(p.Privilege, r.Privilege, StringComparison.OrdinalIgnoreCase) && p.Depth == r.MinDepth))
            .Select(r => $"{r.Feature}: {r.Privilege} at {r.MinDepth}")
            .ToList();

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    internal static string Mutate(string json, Action<JsonObject> change)
    {
        var file = JsonNode.Parse(json)!.AsObject();
        change(file);
        return file.ToJsonString();
    }

    private static string With(XDocument doc, Action<XDocument> change)
    {
        var copy = new XDocument(doc);
        change(copy);
        return copy.ToString();
    }

    private static XElement Element(XDocument doc, string localName) => doc.Descendants().First(e => e.Name.LocalName == localName);

    private static XElement Privilege(XDocument doc, string name) =>
        doc.Descendants().Single(e => e.Name.LocalName == "RolePrivilege" && (string?)e.Attribute("name") == name);

    private static string Role(string name, params (string Privilege, string Level)[] privileges) =>
        new XElement("Role", new XAttribute("name", name),
            new XElement("RolePrivileges", privileges.Select(p =>
                new XElement("RolePrivilege", new XAttribute("name", p.Privilege), new XAttribute("level", p.Level))))).ToString();

    private static FeatureRolePrivilegeGuardTests.Requirement Row(string[] roles, string privilege, string depth) =>
        new("Seeded row", roles, privilege, depth, "seeded");
}
