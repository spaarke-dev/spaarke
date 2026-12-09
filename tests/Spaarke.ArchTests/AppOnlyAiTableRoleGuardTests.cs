using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// No source-controlled security role may hold any privilege (Read, Write, Create, Delete, Append, AppendTo, Assign, Share), at any
/// depth, on the app-only AI tables: <c>sprk_playbookrun</c>, <c>sprk_playbooknoderun</c>, <c>sprk_AIChatMessage</c> and
/// <c>sprk_AIChatSummary</c>. These tables are written and read only by the app, so end users need no privilege on them
/// (uac-r2: align app-only table privileges):
/// <list type="bullet">
/// <item>The run tables: the BFF reads and writes them only as the app (<c>PlaybookRunRecordStore</c>, through
/// <c>IGenericEntityService</c>); no client code reads them.</item>
/// <item>The chat tables: the BFF reads and writes them only as the app (<c>ChatDataverseRepository</c>, through
/// <c>IGenericEntityService</c>); no client code reads them. Per-user scoping of chat sessions lives in the session store's
/// <c>ownerOid</c> (<c>SessionOwnershipFilter</c>, <c>SessionPersistenceService</c>), not in Dataverse.</item>
/// </list>
/// <c>sprk_AIChatContextMap</c> is a configuration table and is not guarded here.
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI).
/// </summary>
/// <remarks>
/// Scans EVERY <c>*.xml</c> role file under <c>src/dataverse/solutions/SpaarkeMaster/Roles</c>, the only source-controlled role
/// definitions, so a new role file is covered without a list to update. Names match case-insensitively and exactly, so
/// <c>prvReadsprk_playbookrunx</c> and <c>prvReadsprk_playbook</c> are not matches. An empty folder, or a file that does not parse
/// or holds no privileges, fails the guard rather than passing it.
/// </remarks>
public class AppOnlyAiTableRoleGuardTests
{
    /// <summary>
    /// Role files allowed to hold a privilege on the app-only tables, with the reason. Empty: no role needs one.
    /// Any entry needs uac-r2 sign-off.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> AllowedRoleFiles =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The fewest role files the folder may hold; fewer means the scan is looking at the wrong folder.</summary>
    private const int MinimumRoleFiles = 14;

    private static readonly string[] Verbs =
        ["prvRead", "prvWrite", "prvCreate", "prvDelete", "prvAppend", "prvAppendTo", "prvAssign", "prvShare"];

    /// <summary>The app-only tables, by schema name (the casing the role files and Entity.xml use).</summary>
    internal static readonly string[] AppOnlyTables =
        ["sprk_playbookrun", "sprk_playbooknoderun", "sprk_AIChatMessage", "sprk_AIChatSummary"];

    /// <summary>The 32 guarded privilege names: 8 kinds x 4 tables.</summary>
    internal static readonly string[] AppOnlyTablePrivileges =
        AppOnlyTables.SelectMany(t => Verbs.Select(v => v + t)).ToArray();

    private static string RolesRoot =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Roles");

    private static string[] RoleFiles() =>
        Directory.Exists(RolesRoot)
            ? Directory.GetFiles(RolesRoot, "*.xml", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal).ToArray()
            : [];

    [Fact(DisplayName = "Security roles: none holds any privilege on the app-only AI tables (playbook run, node run, chat message, chat summary)")]
    public void NoRoleHoldsAppOnlyTablePrivileges()
    {
        var violations = new List<string>();
        foreach (var path in RoleFiles())
        {
            var file = Path.GetFileName(path);
            if (AllowedRoleFiles.ContainsKey(file))
            {
                continue;
            }

            violations.AddRange(AppOnlyTableGrants(File.ReadAllText(path)).Select(v => $"{file}: {v}"));
        }

        Assert.True(violations.Count == 0,
            "A security role holds a privilege on an app-only AI table (sprk_playbookrun, sprk_playbooknoderun, sprk_AIChatMessage, "
            + "sprk_AIChatSummary). These tables are written and read only by the app, so end users need no privilege. "
            + "Remove the privilege:\n  " + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "App-only table role guard non-vacuity: the Roles folder holds role files that each parse and hold privileges")]
    public void RoleFilesAreNotEmpty()
    {
        var files = RoleFiles();
        Assert.True(files.Length >= MinimumRoleFiles,
            $"Expected at least {MinimumRoleFiles} role files in {RolesRoot}, found {files.Length}. Repo root resolved to '{SourceScan.RepoRoot}'.");
        foreach (var path in files)
        {
            var count = XDocument.Parse(File.ReadAllText(path)).Descendants()
                .Count(e => e.Name.LocalName == "RolePrivilege");
            Assert.True(count > 0,
                $"{Path.GetFileName(path)} parsed but holds no RolePrivilege, so the app-only table role guard would pass vacuously.");
        }
    }

    [Fact(DisplayName = "App-only table role guard: every allow-list entry names an existing role file")]
    public void AllowListNamesExistingFiles()
    {
        var names = RoleFiles().Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in AllowedRoleFiles)
        {
            Assert.True(names.Contains(entry.Key), $"Allow-list entry '{entry.Key}' names no role file in {RolesRoot}.");
            Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"Allow-list entry '{entry.Key}' has no reason.");
        }
    }

    [Fact(DisplayName = "App-only table role guard control: Read at Global and Write at Basic and Deep (upper case) are reported")]
    public void GuardFiresOnRunTablePrivileges()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000001}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_playbookrun" level="Global" />
                <RolePrivilege name="prvReadsprk_playbooknoderun" level="Global" />
                <RolePrivilege name="prvReadsprk_signal" level="Basic" />
              </RolePrivileges>
            </Role>
            """;

        var found = AppOnlyTableGrants(role);

        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f.Contains("prvReadsprk_playbookrun (Global)", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvReadsprk_playbooknoderun (Global)", StringComparison.Ordinal));

        const string upperRole = """
            <Role id="{00000000-0000-0000-0000-000000000003}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="PRVWRITESPRK_PLAYBOOKRUN" level="Basic" />
                <RolePrivilege name="PRVWRITESPRK_PLAYBOOKNODERUN" level="Deep" />
              </RolePrivileges>
            </Role>
            """;

        var upper = AppOnlyTableGrants(upperRole);
        Assert.Equal(2, upper.Count);
        Assert.Contains(upper, f => f.Contains("PRVWRITESPRK_PLAYBOOKRUN (Basic)", StringComparison.Ordinal));
        Assert.Contains(upper, f => f.Contains("PRVWRITESPRK_PLAYBOOKNODERUN (Deep)", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "App-only table role guard control: Read at Deep on the chat tables (mixed and lower case) is reported")]
    public void GuardFiresOnChatTablePrivileges()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000004}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_AIChatMessage" level="Deep" />
                <RolePrivilege name="prvreadsprk_aichatsummary" level="Deep" />
                <RolePrivilege name="prvReadsprk_AIChatContextMap" level="Deep" />
              </RolePrivileges>
            </Role>
            """;

        var found = AppOnlyTableGrants(role);

        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f.Contains("prvReadsprk_AIChatMessage (Deep)", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvreadsprk_aichatsummary (Deep)", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "App-only table role guard control: every one of the 32 privilege names is reported")]
    public void GuardCoversAllPrivilegeNames()
    {
        Assert.Equal(32, AppOnlyTablePrivileges.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var role = "<Role><RolePrivileges>"
            + string.Concat(AppOnlyTablePrivileges.Select(p => $"<RolePrivilege name=\"{p}\" level=\"Global\" />"))
            + "</RolePrivileges></Role>";

        Assert.Equal(32, AppOnlyTableGrants(role).Count);
    }

    [Fact(DisplayName = "App-only table role guard control: look-alike names and other tables are not reported")]
    public void GuardIgnoresLookAlikesAndOtherTables()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000002}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_playbookrunx" level="Global" />
                <RolePrivilege name="prvReadsprk_playbook" level="Global" />
                <RolePrivilege name="prvReadsprk_playbooknode" level="Global" />
                <RolePrivilege name="prvReadsprk_playbooknoderunx" level="Global" />
                <RolePrivilege name="xprvReadsprk_playbookrun" level="Global" />
                <RolePrivilege name="prvReadsprk_analysisplaybook" level="Global" />
                <RolePrivilege name="prvReadsprk_AIChatContextMap" level="Deep" />
                <RolePrivilege name="prvReadsprk_AIChatMessageX" level="Deep" />
                <RolePrivilege name="prvReadsprk_AIChat" level="Deep" />
                <RolePrivilege name="prvWritesprk_signal" level="Deep" />
              </RolePrivileges>
            </Role>
            """;

        Assert.Empty(AppOnlyTableGrants(role));
    }

    /// <summary>Every <c>RolePrivilege</c> naming one of the guarded privileges exactly (case-insensitive), as "name (level)".</summary>
    internal static List<string> AppOnlyTableGrants(string roleXml) =>
        XDocument.Parse(roleXml)
            .Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .Where(p => AppOnlyTablePrivileges.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Select(p => $"{p.Name} ({p.Level})")
            .ToList();
}
