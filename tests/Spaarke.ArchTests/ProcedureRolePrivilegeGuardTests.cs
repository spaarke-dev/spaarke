using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 tasks 081 and 121: the Procedure tables are written only by the BFF (ProcedureService), so no source-controlled Spaarke role
/// may grant a person a way around it, and no external role reaches them.
/// <list type="bullet">
/// <item><b>Never</b> (ontology-r1 080 review, 2026-10-21): no role holds Create or Write on <c>sprk_procedureversion</c> or
/// <c>sprk_procedureassignment</c>. <c>sprk_procedureversion.sprk_procedure</c> is an alternate-key column and cannot be field-secured, so a
/// holder could re-parent or create versions directly in Dataverse, outside I-P1 (no overlap) and I-P5 (billing admin + Write).</item>
/// <item><b>The agreed grants only</b> (task 121; uac-r2 agreement e876f5b6ff with its clarification ca894866e3, 2026-12-06, after uac-r2
/// task 191). <see cref="AgreedGrants"/> is
/// the whole list of privileges a source role file holds on <c>sprk_procedure</c>, <c>sprk_procedureversion</c> and
/// <c>sprk_procedureassignment</c>; anything else, at any depth, is reported:
///   <list type="bullet">
///   <item>Spaarke Billing Administrator: Create, Read and Write at Global on the Procedure and Read at Global on the Procedure Version (D-76).</item>
///   <item>Spaarke Billing Administrator: Read at Deep on the Procedure Assignment (task 084f, EB-D-220, uac-r2 agreed 2026-11-12). It is the
///   one grant on that table: 121 adds nothing there (uac-r2 condition 3 and its clarification).</item>
///   </list>
/// This replaces the temporary until-191 rule, which allowed nothing beyond the 089e and 084f reads at Deep. <b>Not in source:</b> the O-6
/// Read of Spaarke Core User (uac-r2 condition 1) is applied per environment by <c>scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1</c>
/// only, behind its placement checks (uac-r2 condition 6). A role file ships with every SpaarkeMaster release import, so a Core User grant
/// in source would reach environments the condition excludes; the guard reports it there like any other unagreed grant.
/// Roles defined in <c>config/*-role.json</c> and applied by script are outside this guard by
/// uac-r2's decision (e0d6279d0a, Q2 = a): their own guards pin them, and the script's runtime placement check covers EVERY role a
/// flagged-external user holds (directly, through a team or through its unit's default team), whatever its source. The source-only scope
/// is not a gap.</item>
/// <item><b>The Stored File stays dark, with one agreed exception</b> (ebilling-r1 task 086; ontology-r1 088 gate K-d; uac-r2 condition 4):
/// no source role holds ANY privilege on <c>sprk_storedfile</c>, until a separate uac-r2 agreement. Its rows are written and served only
/// by the BFF (StoredFileService); its grants are held only by roles applied by script from <c>config/*-role.json</c>, which are not
/// source role files. The one agreement is <see cref="ApproverStoredFileRead"/>: Spaarke Onboarding Approver holds
/// <c>prvReadsprk_StoredFile</c> at Basic (uac-r2, 2026-12-09, spaarke-data-onboarding-r1 036c). Basic is exactly that role, that
/// privilege and that depth: Local on the same role is refused, as is every other role and every other verb.</item>
/// <item><b>External roles hold nothing</b> on the three Procedure tables or the Stored File (uac-r2 condition 2): neither the External
/// Collaborator role's definition (<c>config/external-collaborator-role.json</c>) nor a source
/// role file carrying its name. The agreed list names no external role, so a role file is covered by the rule above; the JSON file is
/// checked by <see cref="ExternalRoleGrants"/>.</item>
/// </list>
/// Enforced by: this guard. Maintenance: a new grant on these tables is added to <c>config/billing-admin-role-grants.json</c>
/// <c>procedureGrants</c> (which <see cref="AgreedGrants"/> reads) only with uac-r2's written agreement, cited in the row's <c>reason</c>;
/// a further grant on the Stored File needs its own uac-r2 agreement, recorded beside <see cref="ApproverStoredFileRead"/>.
/// </summary>
/// <remarks>
/// Scans every role definition in the repo: <c>src/dataverse/solutions/**/Roles/*.xml</c>, recursively, so a role added to any solution
/// (not only SpaarkeMaster) is covered (uac-r2 review item C, 2026-10-22). The BFF application user's role is not among them. Any depth
/// counts. The live half is <c>scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 -Verify</c>, the External Collaborator script's
/// -Verify, and uac-r2's own live checks. Matching is exact on <c>prv{Action}{table}</c>, case-insensitive (Dataverse
/// spells the table by its schema name); the role name is matched exactly.
/// </remarks>
public class ProcedureRolePrivilegeGuardTests
{
    private const string CoreUser = "Spaarke Core User";
    private const string BillingAdministrator = "Spaarke Billing Administrator";

    /// <summary>
    /// Every privilege a source role may hold on the three Procedure tables: (role name, privilege, depth), all exact (the privilege name
    /// case-insensitive, as the scan). Read from <c>config/billing-admin-role-grants.json</c> <c>procedureGrants</c>, the list
    /// <c>scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1</c> applies; each row cites its agreement in its <c>reason</c> (task 121,
    /// D-76: uac-r2 e876f5b6ff; task 084f, EB-D-220, kept by uac-r2 condition 3 as clarified in ca894866e3). See the class summary.
    /// </summary>
    private static readonly (string Role, string Privilege, string Level)[] AgreedGrants =
        BillingAdminRoleGrants.Live.ProcedureGrants.Select(g => (BillingAdminRoleGrants.Live.RoleName, g.Privilege, g.Depth)).ToArray();

    /// <summary>The tables an external role never reaches (uac-r2 condition 2).</summary>
    private static readonly string[] ExternalNeverTables = { "sprk_procedure", "sprk_procedureversion", "sprk_procedureassignment", "sprk_storedfile" };

    private const string Verbs = "Create|Read|Write|Delete|Append|AppendTo|Assign|Share";

    private static readonly Regex CreateOrWriteOnVersionOrAssignment = new(
        "^prv(Create|Write)(sprk_procedureversion|sprk_procedureassignment)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AnyOnProcedureTables = new(
        $"^prv({Verbs})(sprk_procedure|sprk_procedureversion|sprk_procedureassignment)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The Stored File rule (task 086), kept by uac-r2 condition 4 until a separate agreement; the one agreement is
    /// <see cref="ApproverStoredFileRead"/>.</summary>
    private static readonly Regex AnyOnStoredFile = new(
        $"^prv({Verbs})sprk_storedfile$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The only privilege any source role holds on <c>sprk_storedfile</c>: (Spaarke Onboarding Approver, prvReadsprk_StoredFile, Basic).
    /// uac-r2's agreement of 2026-12-09 (spaarke-data-onboarding-r1 task 036c, owner D-ON-24): AGREED at User (Basic) depth, NO at Local
    /// (Business Unit). Local reads every sprk_storedfile row anyone in the unit owns, including other features' files; Basic reads the
    /// rows the user, or an owner team the user belongs to, owns, and the validation report is owned by the approver team
    /// (ImportBatchFilingLookups). Role, privilege and depth are all exact (the privilege name case-insensitive, as the scan).
    /// </summary>
    private static readonly (string Role, string Privilege, string Level) ApproverStoredFileRead =
        ("Spaarke Onboarding Approver", "prvReadsprk_StoredFile", "Basic");

    private static readonly Regex AnyOnExternalNeverTables = new(
        $"^prv({Verbs})(sprk_procedure|sprk_procedureversion|sprk_procedureassignment|sprk_storedfile)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact(DisplayName = "081/121: source roles hold only the agreed grants on the Procedure tables, never Create/Write on versions or assignments, nothing on the Stored File")]
    public void SourceRolesHoldOnlyTheAgreedProcedureGrants()
    {
        var solutionsRoot = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
        var roles = RoleFiles(solutionsRoot);
        Assert.True(roles.Count >= 12,
            $"Scanner found only {roles.Count} role definitions under {solutionsRoot}/**/Roles (expected >= 12). Repo root resolved to '{SourceScan.RepoRoot}'.");
        Assert.Contains(roles, r => r.Contains(Path.Combine("SpaarkeMaster", "Roles"), StringComparison.OrdinalIgnoreCase)); // non-vacuity
        // Non-vacuity: the files parse and carry privileges (a renamed element would otherwise make every role look clean).
        Assert.True(roles.Sum(r => XDocument.Parse(File.ReadAllText(r)).Descendants().Count(e => e.Name.LocalName == "RolePrivilege")) >= 100,
            "The role definitions carry fewer than 100 RolePrivilege elements in all; the scanner is not reading what it should.");

        var violations = roles
            .SelectMany(path => Violations(File.ReadAllText(path)).Select(v => $"{Path.GetRelativePath(SourceScan.RepoRoot, path)}: {v}"))
            .ToList();

        Assert.True(violations.Count == 0,
            "A Spaarke role grants a privilege on a Procedure table or the Stored File that uac-r2 has not agreed. Procedures are written only "
            + "by the BFF (ebilling-r1 081; ontology-r1 080 review: sprk_procedureversion.sprk_procedure cannot be field-secured); the agreed "
            + "grants are listed in this guard (task 121, uac-r2 e876f5b6ff / ca894866e3), and the Stored File gets none beyond the Onboarding "
            + "Approver's Read at Basic (uac-r2, 2026-12-09) until a further uac-r2 agreement. Remove the grant or agree it with uac-r2:\n  " + string.Join("\n  ", violations));

        // Non-vacuity: the agreed grants are really in the role files (a renamed role would otherwise pass by holding nothing).
        var held = roles.SelectMany(path => Grants(File.ReadAllText(path))).ToHashSet();
        foreach (var agreed in AgreedGrants)
        {
            Assert.Contains(held, h => h.Role == agreed.Role && string.Equals(h.Privilege, agreed.Privilege, StringComparison.OrdinalIgnoreCase) && h.Level == agreed.Level);
        }
    }

    [Fact(DisplayName = "081/121 must-fire: Create/Write on a version or an assignment, any unagreed Procedure grant and any Stored File grant are reported")]
    public void GuardFiresOnTheForbiddenGrants()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000001}" name="Spaarke Basic User">
              <RolePrivileges>
                <RolePrivilege name="prvCreatesprk_ProcedureVersion" level="Deep" />
                <RolePrivilege name="prvWritesprk_procedureassignment" level="Basic" />
                <RolePrivilege name="prvReadsprk_procedure" level="Global" />
                <RolePrivilege name="prvAppendTosprk_procedureversion" level="Deep" />
                <RolePrivilege name="prvReadsprk_StoredFile" level="Basic" />
              </RolePrivileges>
            </Role>
            """;

        var found = Violations(role);

        Assert.Equal(5, found.Count);
        Assert.Contains(found, f => f.Contains("prvCreatesprk_ProcedureVersion", StringComparison.Ordinal) && f.Contains("never", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvWritesprk_procedureassignment", StringComparison.Ordinal) && f.Contains("never", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvReadsprk_procedure (Global)", StringComparison.Ordinal) && f.Contains("not an agreed", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvAppendTosprk_procedureversion", StringComparison.Ordinal) && f.Contains("not an agreed", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvReadsprk_StoredFile", StringComparison.Ordinal) && f.Contains("Stored File", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "121: the agreed grants pass; another depth, privilege, role or a look-alike role name is reported")]
    public void GuardAllowsExactlyTheAgreedGrants()
    {
        // must-not-fire: every agreed grant, alone and together in its role
        foreach (var (roleName, privilege, level) in AgreedGrants)
        {
            Assert.Empty(Violations(Role(roleName, (privilege, level))));
        }

        // must-fire (uac-r2 condition 6, option A): Core User's O-6 Reads (the grants file's coreUser.grants) are applied by script
        // only, never shipped in a role file
        var o6 = BillingAdminRoleGrants.Live.CoreUserGrants.Select(g => (g.Privilege, g.Depth)).ToArray();
        Assert.NotEmpty(o6);
        Assert.Equal(o6.Length, Violations(Role(BillingAdminRoleGrants.Live.CoreUserRoleName, o6)).Count);
        Assert.Empty(Violations(Role(BillingAdministrator, AgreedGrants.Where(a => a.Role == BillingAdministrator).Select(a => (a.Privilege, a.Level)).ToArray())));

        // must-not-fire: an agreed grant spelled in another case (role files and exports vary the table part's casing)
        Assert.Empty(Violations(Role(BillingAdministrator, ("prvReadsprk_ProcedureVersion", "Global"), ("prvCreatesprk_Procedure", "Global"))));

        // must-fire: each agreed grant at another depth, in another role, and in a look-alike role
        foreach (var (roleName, privilege, level) in AgreedGrants)
        {
            foreach (var other in new[] { "Basic", "Local", "Deep", "Global" }.Where(l => l != level))
            {
                Assert.Single(Violations(Role(roleName, (privilege, other))));
            }

            Assert.Single(Violations(Role("Spaarke Basic User", (privilege, level))));
            Assert.Single(Violations(Role(roleName + " Copy", (privilege, level))));
        }

        // must-fire: what the agreement does not give
        Assert.Single(Violations(Role(CoreUser, ("prvWritesprk_procedure", "Global"))));
        Assert.Single(Violations(Role(CoreUser, ("prvReadsprk_procedureassignment", "Deep"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvDeletesprk_procedure", "Global"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvSharesprk_procedure", "Global"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvAssignsprk_procedure", "Global"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvAppendTosprk_procedure", "Global"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvDeletesprk_procedureversion", "Global"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvAppendsprk_procedureassignment", "Deep"))));

        // the never-rule holds for the Billing Administrator too, at any depth
        foreach (var table in new[] { "sprk_procedureversion", "sprk_procedureassignment" })
        {
            foreach (var verb in new[] { "Create", "Write" })
            {
                var finding = Assert.Single(Violations(Role(BillingAdministrator, ($"prv{verb}{table}", "Global"))));
                Assert.Contains("never", finding, StringComparison.Ordinal);
            }
        }

        // the Stored File stays dark for every role, including the two that hold Procedure grants
        Assert.Single(Violations(Role(CoreUser, ("prvReadsprk_storedfile", "Global"))));
        Assert.Single(Violations(Role(BillingAdministrator, ("prvReadsprk_storedfile", "Deep"))));
    }

    [Fact(DisplayName = "036c/uac-r2 2026-12-09: only the Onboarding Approver's Read on the Stored File at Basic passes; Local, Deep, Global, another role or another verb is reported")]
    public void GuardAllowsOnlyTheApproversStoredFileReadAtBasic()
    {
        var (approver, privilege, basic) = ApproverStoredFileRead;

        // must-not-fire: the agreed grant, alone, in another spelling of the table part, and alongside the role's other two Reads
        Assert.Empty(Violations(Role(approver, (privilege, basic))));
        Assert.Empty(Violations(Role(approver, ("prvReadsprk_storedfile", basic))));
        Assert.Empty(Violations(Role(approver, ("prvReadsprk_ImportBatch", basic), ("prvReadsprk_ProcessingJob", basic), (privilege, basic))));

        // must-fire: the same role and privilege at Local (uac-r2 refused it), Deep or Global
        foreach (var other in new[] { "Local", "Deep", "Global" })
        {
            var finding = Assert.Single(Violations(Role(approver, (privilege, other))));
            Assert.Contains($"{privilege} ({other})", finding, StringComparison.Ordinal);
            Assert.Contains("Stored File", finding, StringComparison.Ordinal);
        }

        // must-fire: every other role holding it, at Basic and at every other depth (a look-alike role name included)
        foreach (var role in new[] { CoreUser, BillingAdministrator, "Spaarke Basic User", approver + " Copy", approver.ToUpperInvariant(), ExternalCollaboratorRoleGuardTests.RoleName })
        {
            foreach (var level in new[] { "Basic", "Local", "Deep", "Global" })
            {
                Assert.Single(Violations(Role(role, (privilege, level))));
            }
        }

        // must-fire: every other verb on the Stored File for this role, at Basic and at Local
        foreach (var verb in new[] { "Create", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" })
        {
            foreach (var level in new[] { "Basic", "Local" })
            {
                Assert.Single(Violations(Role(approver, ($"prv{verb}sprk_storedfile", level))));
            }
        }

        // must-not-fire: a look-alike table is not the Stored File
        Assert.Empty(Violations(Role(approver, ("prvReadsprk_storedfileversion", "Local"))));
    }

    [Fact(DisplayName = "121 must-fire: a role file named for the External Collaborator holding any agreed Procedure grant is reported")]
    public void GuardFiresOnAnExternalRoleFileHoldingAProcedureGrant()
    {
        foreach (var (_, privilege, level) in AgreedGrants)
        {
            Assert.Single(Violations(Role(ExternalCollaboratorRoleGuardTests.RoleName, (privilege, level))));
        }

        Assert.Single(Violations(Role(ExternalCollaboratorRoleGuardTests.RoleName, ("prvReadsprk_storedfile", "Basic"))));
    }

    [Fact(DisplayName = "121 O-6: the grants file gives Core User exactly Read Global on the Procedure and the Procedure Version")]
    public void TheFileGivesCoreUserExactlyTheTwoO6Reads()
    {
        var g = BillingAdminRoleGrants.Live;
        Assert.Equal(CoreUser, g.CoreUserRoleName);
        Assert.Equal(AgreedCoreUserGrants.Length, g.CoreUserGrants.Count);
        var findings = CoreUserGrantFindings(g);
        Assert.True(findings.Count == 0,
            $"config/{BillingAdminRoleGrants.FileName} coreUser.grants differs from the O-6 agreement (uac-r2 e876f5b6ff, condition 1: Read at "
            + "Global on sprk_procedure and sprk_procedureversion, nothing else). A change needs uac-r2's written agreement and a change to "
            + "AgreedCoreUserGrants:\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "121 O-6 must-fire: a Core User row beyond, missing from or repeating the two O-6 Reads is reported")]
    public void CoreUserGrantFindingsFireOnEveryDifference()
    {
        var good = BillingAdminRoleGrants.LiveJson();
        Assert.Empty(CoreUserGrantFindings(BillingAdminRoleGrants.Parse(good))); // must-not-fire: the live file

        foreach (var (change, expected) in new (Action<JsonObject>, string)[]
        {
            (f => ((JsonArray)f["coreUser"]!["grants"]!).Add(GrantRow("sprk_procedure", "Write", "Global")), "not agreed (O-6 is two Reads at Global): Write Global on sprk_procedure"),
            (f => ((JsonArray)f["coreUser"]!["grants"]!).Add(GrantRow("sprk_procedureassignment", "Read", "Deep")), "not agreed (O-6 is two Reads at Global): Read Deep on sprk_procedureassignment"),
            (f => f["coreUser"]!["grants"]![0]!["depth"] = "Deep", "missing: Read Global on sprk_procedure"),
            (f => ((JsonArray)f["coreUser"]!["grants"]!).RemoveAt(1), "missing: Read Global on sprk_procedureversion"),
            (f => ((JsonArray)f["coreUser"]!["grants"]!).Add(GrantRow("sprk_procedure", "Read", "Global")), "repeated: Read Global on sprk_procedure"),
        })
        {
            var findings = CoreUserGrantFindings(BillingAdminRoleGrants.Parse(BillingAdminRoleGrantsFileGuardTests.Mutate(good, change)));
            Assert.Contains(expected, findings);
        }
    }

    [Fact(DisplayName = "081/121: no row of the grants file breaks a never-rule (Create/Write on a version or an assignment, anything on the Stored File)")]
    public void NoGrantsFileRowBreaksANeverRule()
    {
        var g = BillingAdminRoleGrants.Live;
        Assert.NotEmpty(g.ProcedureGrants); // non-vacuity: both lists are scanned
        Assert.NotEmpty(g.CoreUserGrants);

        var findings = FileNeverRuleFindings(g);

        Assert.True(findings.Count == 0,
            $"config/{BillingAdminRoleGrants.FileName} asks the script to grant what no agreement allows (ebilling-r1 081; uac-r2 condition 4). "
            + "Remove the row:\n  " + string.Join("\n  ", findings));
    }

    [Fact(DisplayName = "081/121 must-fire: a never-rule grant in procedureGrants or coreUser.grants is reported")]
    public void FileNeverRuleFindingsFireOnEveryList()
    {
        var good = BillingAdminRoleGrants.LiveJson();
        Assert.Empty(FileNeverRuleFindings(BillingAdminRoleGrants.Parse(good))); // must-not-fire: the live file

        foreach (var (list, table, verb, expected) in new[]
        {
            ("coreUser", "sprk_procedureversion", "Create", "never"),
            ("coreUser", "sprk_procedureassignment", "Write", "never"),
            ("coreUser", "sprk_storedfile", "Read", "Stored File"),
            ("procedureGrants", "sprk_procedureversion", "Write", "never"),
            ("procedureGrants", "sprk_procedureassignment", "Create", "never"),
            ("procedureGrants", "sprk_storedfile", "Read", "Stored File"),
        })
        {
            var bad = BillingAdminRoleGrantsFileGuardTests.Mutate(good, f =>
                ((JsonArray)(list == "coreUser" ? f["coreUser"]!["grants"]! : f["procedureGrants"]!)).Add(GrantRow(table, verb, "Global")));
            var finding = Assert.Single(FileNeverRuleFindings(BillingAdminRoleGrants.Parse(bad)));
            Assert.Contains($"prv{verb}{table} (Global)", finding, StringComparison.Ordinal);
            Assert.Contains(expected, finding, StringComparison.Ordinal);
            Assert.StartsWith(list == "coreUser" ? CoreUser : BillingAdministrator, finding, StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "121: the grants file's placement-check tables are exactly the tables an external role never reaches")]
    public void ThePlacementCheckTablesAreTheExternalNeverTables()
    {
        var findings = PlacementTableFindings(BillingAdminRoleGrants.Live);
        Assert.True(findings.Count == 0,
            $"config/{BillingAdminRoleGrants.FileName} placementCheckTables and ExternalNeverTables (uac-r2 condition 2) disagree. Change both "
            + "together, with uac-r2's agreement:\n  " + string.Join("\n  ", findings));

        // must-fire: a table dropped from, or added to, the file's list
        var good = BillingAdminRoleGrants.LiveJson();
        Assert.Equal("placementCheckTables lacks sprk_procedureassignment, which ExternalNeverTables names", Assert.Single(PlacementTableFindings(
            BillingAdminRoleGrants.Parse(BillingAdminRoleGrantsFileGuardTests.Mutate(good, f => ((JsonArray)f["placementCheckTables"]!).RemoveAt(2))))));
        Assert.Equal("placementCheckTables names sprk_matter, which ExternalNeverTables does not", Assert.Single(PlacementTableFindings(
            BillingAdminRoleGrants.Parse(BillingAdminRoleGrantsFileGuardTests.Mutate(good, f =>
                ((JsonArray)f["placementCheckTables"]!).Add(new JsonObject { ["logicalName"] = "sprk_matter", ["kind"] = "procedure" }))))));
    }

    private static JsonObject GrantRow(string table, string verb, string depth) =>
        new() { ["table"] = table, ["verb"] = verb, ["depth"] = depth, ["reason"] = "seeded" };

    [Fact(DisplayName = "121: the External Collaborator definition grants nothing on the Procedure tables or the Stored File")]
    public void TheExternalCollaboratorDefinitionGrantsNothingOnTheProcedureTables()
    {
        var json = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", ExternalCollaboratorRoleGuardTests.FileName));

        // Non-vacuity: the file is the one the script reads and still carries grants to scan.
        var file = Assert.IsType<JsonObject>(JsonNode.Parse(json));
        Assert.Equal(ExternalCollaboratorRoleGuardTests.RoleName, (string?)file["roleName"]);
        Assert.True(file["lineage"] is JsonArray { Count: > 0 }, "The External Collaborator definition has no lineage entries; the scan would prove nothing.");

        Assert.Empty(ExternalRoleGrants(json));
    }

    [Fact(DisplayName = "121 must-fire: a Procedure-table or Stored File grant anywhere in an External Collaborator definition is reported; other grants are not")]
    public void ExternalRoleGrants_ReportsEveryGrantOnTheNeverTables()
    {
        const string bad = """
            {
              "roleName": "Spaarke External Collaborator",
              "lineage": [
                { "logicalName": "sprk_matter", "access": ["Read"] },
                { "logicalName": "sprk_Procedure", "access": ["Read"] }
              ],
              "catalogs": [ { "logicalName": "sprk_procedureversion", "access": ["Read"], "depth": "Global" } ],
              "platform": [
                { "privilegeName": "prvReadsprk_procedureassignment", "depth": "Basic" },
                { "privilegeName": "prvAppendTosprk_StoredFile", "depth": "Basic" },
                { "privilegeName": "prvReadUser", "depth": "Local" }
              ],
              "never": [ { "logicalName": "sprk_storedfile" } ]
            }
            """;

        var found = ExternalRoleGrants(bad);

        Assert.Equal(4, found.Count);
        Assert.Contains(found, f => f.StartsWith("lineage: sprk_Procedure", StringComparison.Ordinal));
        Assert.Contains(found, f => f.StartsWith("catalogs: sprk_procedureversion", StringComparison.Ordinal));
        Assert.Contains(found, f => f.StartsWith("platform: prvReadsprk_procedureassignment", StringComparison.Ordinal));
        Assert.Contains(found, f => f.StartsWith("platform: prvAppendTosprk_StoredFile", StringComparison.Ordinal));

        // must-not-fire: grants on other tables, look-alike names, and the never list itself
        const string clean = """
            {
              "lineage": [ { "logicalName": "sprk_procedurex", "access": ["Read"] }, { "logicalName": "sprk_storedfileversion", "access": ["Read"] } ],
              "catalogs": [ { "logicalName": "sprk_practicearea_ref", "access": ["Read"], "depth": "Global" } ],
              "platform": [ { "privilegeName": "prvReadsprk_procedurex", "depth": "Basic" }, { "privilegeName": "prvReadUser", "depth": "Local" } ],
              "never": [ { "logicalName": "sprk_procedure" }, { "logicalName": "sprk_storedfile" } ]
            }
            """;
        Assert.Empty(ExternalRoleGrants(clean));

        // fails closed on a document it cannot read
        Assert.Single(ExternalRoleGrants("not json"));
        Assert.Single(ExternalRoleGrants("[]"));
    }

    [Fact(DisplayName = "081 must-not-fire: other tables, look-alike names and comments are not reported")]
    public void GuardIgnoresOtherGrants()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000002}" name="Spaarke Console User">
              <!-- prvWritesprk_procedureversion is deliberately absent -->
              <RolePrivileges>
                <RolePrivilege name="prvWritesprk_ruleset" level="Deep" />
                <RolePrivilege name="prvWritesprk_procedureversionx" level="Deep" />
                <RolePrivilege name="xprvWritesprk_procedure" level="Deep" />
                <RolePrivilege name="prvWritesprk_policyversion" level="Deep" />
                <RolePrivilege name="prvReadsprk_proceduresource" level="Deep" />
                <RolePrivilege name="prvReadsprk_storedfileversion" level="Deep" />
              </RolePrivileges>
            </Role>
            """;

        Assert.Empty(Violations(role));
    }

    [Fact(DisplayName = "081 controls: the role-file selector finds a Roles/*.xml at any depth and nothing outside a Roles folder")]
    public void RoleFileSelector_FindsNestedRolesOnly()
    {
        var root = Path.Combine(Path.GetTempPath(), "sprk-roles-guard-" + Guid.NewGuid().ToString("N"));
        try
        {
            var nested = Path.Combine(root, "SomeOtherSolution", "src", "Roles");
            Directory.CreateDirectory(nested);
            Directory.CreateDirectory(Path.Combine(root, "SpaarkeMaster", "Entities"));
            File.WriteAllText(Path.Combine(nested, "Role.xml"), "<Role />");                               // must fire
            File.WriteAllText(Path.Combine(root, "SpaarkeMaster", "Entities", "Entity.xml"), "<Entity />");  // must not
            File.WriteAllText(Path.Combine(nested, "Role.txt"), "x");                                       // must not

            var found = RoleFiles(root);

            Assert.Single(found);
            Assert.EndsWith(Path.Combine("Roles", "Role.xml"), found[0], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Role(string name, params (string Privilege, string Level)[] privileges) =>
        new XElement("Role", new XAttribute("name", name),
            new XElement("RolePrivileges", privileges.Select(p =>
                new XElement("RolePrivilege", new XAttribute("name", p.Privilege), new XAttribute("level", p.Level))))).ToString();

    /// <summary>Every <c>*.xml</c> directly in a folder named <c>Roles</c>, at any depth under <paramref name="root"/>.</summary>
    internal static List<string> RoleFiles(string root) =>
        Directory.EnumerateFiles(root, "*.xml", SearchOption.AllDirectories)
            .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "Roles", StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Every privilege in one role definition, as (role, name, level).</summary>
    private static IEnumerable<(string Role, string Privilege, string Level)> Grants(string roleXml)
    {
        var doc = XDocument.Parse(roleXml);
        var roleName = (string?)doc.Root?.Attribute("name") ?? string.Empty;
        return doc.Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (roleName, (string?)e.Attribute("name") ?? string.Empty, (string?)e.Attribute("level") ?? "?"))
            .ToList();
    }

    /// <summary>The forbidden grants in one role definition, as "role: name (level) — rule".</summary>
    internal static List<string> Violations(string roleXml)
    {
        var found = new List<string>();
        foreach (var (roleName, name, level) in Grants(roleXml))
        {
            if (NeverRuleViolation(roleName, name, level) is { } never)
            {
                found.Add(never);
            }
            else if (AnyOnProcedureTables.IsMatch(name)
                && !AgreedGrants.Any(a => a.Role == roleName && string.Equals(a.Privilege, name, StringComparison.OrdinalIgnoreCase) && a.Level == level))
            {
                found.Add($"{roleName}: {name} ({level}) — not an agreed Procedure grant (task 121, uac-r2)");
            }
        }

        return found;
    }

    /// <summary>The rules no agreement lifts, for any role: never Create / Write on a version or an assignment, and nothing on the
    /// Stored File except <see cref="ApproverStoredFileRead"/> (until a further uac-r2 agreement). Null when the privilege breaks neither.</summary>
    private static string? NeverRuleViolation(string roleName, string name, string level)
    {
        if (CreateOrWriteOnVersionOrAssignment.IsMatch(name))
            return $"{roleName}: {name} ({level}) — never (the version's Procedure link cannot be field-secured)";
        if (AnyOnStoredFile.IsMatch(name)
            && !(roleName == ApproverStoredFileRead.Role
                 && string.Equals(name, ApproverStoredFileRead.Privilege, StringComparison.OrdinalIgnoreCase)
                 && level == ApproverStoredFileRead.Level))
            return $"{roleName}: {name} ({level}) — no role holds a Stored File privilege until a separate uac-r2 agreement";
        return null;
    }

    /// <summary>
    /// The never-rules (<see cref="NeverRuleViolation"/>) run over EVERY row the grants file asks a script to apply: the Billing
    /// Administrator's <c>procedureGrants</c> and Core User's <c>coreUser.grants</c>. The role-file scan above cannot see these rows
    /// (Core User's are applied per environment only), so a widening edit to the file would otherwise reach Dataverse with no test failing.
    /// </summary>
    internal static List<string> FileNeverRuleFindings(BillingAdminRoleGrants g) =>
        g.ProcedureGrants.Select(r => (Role: g.RoleName, Row: r))
            .Concat(g.CoreUserGrants.Select(r => (Role: g.CoreUserRoleName, Row: r)))
            .Select(x => NeverRuleViolation(x.Role, x.Row.Privilege, x.Row.Depth))
            .OfType<string>()
            .ToList();

    /// <summary>
    /// Core User's O-6 grants (task 121; uac-r2 e876f5b6ff, condition 1): exactly Read at Global on the Procedure and on the Procedure
    /// Version, nothing else. Hard-coded here, independently of the grants file, so a widening edit to <c>coreUser.grants</c> fails.
    /// </summary>
    internal static readonly (string Table, string Verb, string Depth)[] AgreedCoreUserGrants =
    {
        ("sprk_procedure", "Read", "Global"),
        ("sprk_procedureversion", "Read", "Global"),
    };

    /// <summary>Every way the file's <c>coreUser.grants</c> differ from <see cref="AgreedCoreUserGrants"/>: a row missing, a row beyond
    /// them (another verb, table or depth), or a repeated row.</summary>
    internal static List<string> CoreUserGrantFindings(BillingAdminRoleGrants g)
    {
        var rows = g.CoreUserGrants.Select(r => (r.Table, r.Verb, r.Depth)).ToList();
        var findings = new List<string>();
        findings.AddRange(AgreedCoreUserGrants.Where(a => !rows.Contains(a)).Select(a => $"missing: {a.Verb} {a.Depth} on {a.Table}"));
        findings.AddRange(rows.Where(r => !AgreedCoreUserGrants.Contains(r)).Select(r => $"not agreed (O-6 is two Reads at Global): {r.Verb} {r.Depth} on {r.Table}"));
        findings.AddRange(rows.GroupBy(r => r).Where(x => x.Count() > 1).Select(x => $"repeated: {x.Key.Verb} {x.Key.Depth} on {x.Key.Table}"));
        return findings;
    }

    /// <summary>The tables the grants file names for the placement checks (<c>placementCheckTables</c>) against
    /// <see cref="ExternalNeverTables"/>: each table one side names and the other does not.</summary>
    internal static List<string> PlacementTableFindings(BillingAdminRoleGrants g)
    {
        var file = g.ProcedureTables.Append(g.StoredFileTable).ToList();
        return file.Where(t => !ExternalNeverTables.Contains(t, StringComparer.Ordinal)).Select(t => $"placementCheckTables names {t}, which ExternalNeverTables does not")
            .Concat(ExternalNeverTables.Where(t => !file.Contains(t, StringComparer.Ordinal)).Select(t => $"placementCheckTables lacks {t}, which ExternalNeverTables names"))
            .ToList();
    }

    /// <summary>
    /// Every grant the External Collaborator definition makes on the Procedure tables or the Stored File, as "section: name": a
    /// <c>lineage</c> or <c>catalogs</c> entry naming one of them, or a <c>platform</c> privilege on one of them. A document that is not a
    /// JSON object is one finding (fails closed). The <c>never</c> list grants nothing and is not read here.
    /// </summary>
    internal static List<string> ExternalRoleGrants(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return [$"not JSON: {ex.Message}"];
        }

        if (root is not JsonObject file)
            return ["the document is not an object"];

        var found = new List<string>();
        foreach (var section in new[] { "lineage", "catalogs" })
        {
            foreach (var table in Names(file, section, "logicalName"))
            {
                if (ExternalNeverTables.Contains(table, StringComparer.OrdinalIgnoreCase))
                    found.Add($"{section}: {table} — an external role holds nothing on the Procedure tables or the Stored File");
            }
        }

        foreach (var privilege in Names(file, "platform", "privilegeName"))
        {
            if (AnyOnExternalNeverTables.IsMatch(privilege))
                found.Add($"platform: {privilege} — an external role holds nothing on the Procedure tables or the Stored File");
        }

        return found;
    }

    private static IEnumerable<string> Names(JsonObject file, string section, string field) =>
        file[section] is JsonArray entries
            ? entries.OfType<JsonObject>().Select(e => e[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty)
            : [];
}
