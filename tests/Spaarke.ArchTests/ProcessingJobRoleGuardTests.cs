using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// No source-controlled security role may hold Create, Write, Delete, Share, Assign, Append or AppendTo, at any depth, on
/// <c>sprk_processingjob</c>. Read is allowed. The table's rows are written only by the app (uac-r2: processing job rows are
/// written only by the app), and they serve as person-stamped run records for import-batch four-eyes approval and for rules
/// evaluation, so a user able to edit or delete them could alter those records:
/// <list type="bullet">
/// <item>The BFF and its jobs create, update and delete the rows only as the app: <c>IProcessingJobService</c>
/// (<c>OfficeJobStatusService</c>, the Office workers) and <c>IGenericEntityService</c> (<c>IntakeRunStore</c>, <c>DurableRunRowStore</c>), both forwarded
/// from the app-only <c>IDataverseService</c> (<c>GraphModule</c>). No caller-token client (<c>IDataverseUserClient</c>, OBO)
/// writes the table.</item>
/// <item>No client code writes the table: the Office add-ins read job status through the BFF (<c>/api/office/jobs/{id}</c>).</item>
/// <item>Append and AppendTo: the lookups from a job (<c>sprk_document</c>, <c>sprk_outputdocument</c>,
/// <c>sprk_servicerequest</c>) and to a job (<c>sprk_servicerequest.sprk_currentrun</c>) are set only by the app.</item>
/// </list>
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI).
/// </summary>
/// <remarks>
/// Scans EVERY <c>*.xml</c> role file under <c>src/dataverse/solutions/SpaarkeMaster/Roles</c>, the only source-controlled role
/// definitions, so a new role file is covered without a list to update. Names match case-insensitively and exactly, so
/// <c>prvWritesprk_processingjobx</c> is not a match. An empty folder, or a file that does not parse or holds no privileges,
/// fails the guard rather than passing it.
/// </remarks>
public class ProcessingJobRoleGuardTests
{
    /// <summary>
    /// Role files allowed to hold a non-Read privilege on <c>sprk_processingjob</c>, with the reason. Empty: no source-controlled
    /// role needs one (the admin and platform roles that do are not source-controlled). An entry whose file no longer holds such
    /// a privilege is stale and fails <see cref="AllowListEntriesAreCurrent"/>. Any entry needs uac-r2 sign-off.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> AllowedRoleFiles =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The fewest role files the folder may hold; fewer means the scan is looking at the wrong folder.</summary>
    private const int MinimumRoleFiles = 14;

    private static readonly string[] Verbs =
        ["prvWrite", "prvCreate", "prvDelete", "prvAppend", "prvAppendTo", "prvAssign", "prvShare"];

    /// <summary>The table, by schema name (the casing the role files use).</summary>
    private const string Table = "sprk_ProcessingJob";

    /// <summary>The 7 guarded privilege names: every privilege on the table except Read.</summary>
    internal static readonly string[] GuardedPrivileges = Verbs.Select(v => v + Table).ToArray();

    private static string RolesRoot =>
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Roles");

    private static string[] RoleFiles() =>
        Directory.Exists(RolesRoot)
            ? Directory.GetFiles(RolesRoot, "*.xml", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal).ToArray()
            : [];

    [Fact(DisplayName = "Security roles: none holds Create, Write, Delete, Share, Assign, Append or AppendTo on sprk_processingjob")]
    public void NoRoleHoldsProcessingJobWritePrivileges()
    {
        var violations = new List<string>();
        foreach (var path in RoleFiles())
        {
            var file = Path.GetFileName(path);
            if (AllowedRoleFiles.ContainsKey(file))
            {
                continue;
            }

            violations.AddRange(ProcessingJobGrants(File.ReadAllText(path)).Select(v => $"{file}: {v}"));
        }

        Assert.True(violations.Count == 0,
            "A security role holds a non-Read privilege on sprk_processingjob. Its rows are written only by the app and serve as "
            + "person-stamped run records, so end users hold Read only. Remove the privilege:\n  " + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "Processing job role guard non-vacuity: the Roles folder holds role files that each parse and hold privileges")]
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
                $"{Path.GetFileName(path)} parsed but holds no RolePrivilege, so the processing job role guard would pass vacuously.");
        }
    }

    [Fact(DisplayName = "Processing job role guard: every allow-list entry names an existing role file that still holds a guarded privilege")]
    public void AllowListEntriesAreCurrent()
    {
        var files = RoleFiles().ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in AllowedRoleFiles)
        {
            Assert.True(files.ContainsKey(entry.Key), $"Allow-list entry '{entry.Key}' names no role file in {RolesRoot}.");
            Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"Allow-list entry '{entry.Key}' has no reason.");
            Assert.True(ProcessingJobGrants(File.ReadAllText(files[entry.Key])).Count > 0,
                $"Allow-list entry '{entry.Key}' is stale: the file holds no non-Read privilege on sprk_processingjob. Remove the entry.");
        }
    }

    [Fact(DisplayName = "Processing job role guard control: Write at Basic, Create at Global and Delete at Deep (upper case) are reported")]
    public void GuardFiresOnWritePrivileges()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000001}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="prvWritesprk_ProcessingJob" level="Basic" />
                <RolePrivilege name="prvCreatesprk_ProcessingJob" level="Global" />
                <RolePrivilege name="prvReadsprk_ProcessingJob" level="Basic" />
                <RolePrivilege name="prvWritesprk_document" level="Basic" />
              </RolePrivileges>
            </Role>
            """;

        var found = ProcessingJobGrants(role);

        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f.Contains("prvWritesprk_ProcessingJob (Basic)", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("prvCreatesprk_ProcessingJob (Global)", StringComparison.Ordinal));

        const string upperRole = """
            <Role id="{00000000-0000-0000-0000-000000000002}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="PRVDELETESPRK_PROCESSINGJOB" level="Deep" />
                <RolePrivilege name="prvappendtosprk_processingjob" level="Local" />
              </RolePrivileges>
            </Role>
            """;

        var upper = ProcessingJobGrants(upperRole);
        Assert.Equal(2, upper.Count);
        Assert.Contains(upper, f => f.Contains("PRVDELETESPRK_PROCESSINGJOB (Deep)", StringComparison.Ordinal));
        Assert.Contains(upper, f => f.Contains("prvappendtosprk_processingjob (Local)", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Processing job role guard control: every one of the 7 non-Read privilege names is reported")]
    public void GuardCoversAllPrivilegeNames()
    {
        Assert.Equal(7, GuardedPrivileges.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var role = "<Role><RolePrivileges>"
            + string.Concat(GuardedPrivileges.Select(p => $"<RolePrivilege name=\"{p}\" level=\"Basic\" />"))
            + "</RolePrivileges></Role>";

        Assert.Equal(7, ProcessingJobGrants(role).Count);
    }

    [Fact(DisplayName = "Processing job role guard control: Read, look-alike names and other tables are not reported")]
    public void GuardIgnoresReadLookAlikesAndOtherTables()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000003}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_ProcessingJob" level="Global" />
                <RolePrivilege name="PRVREADSPRK_PROCESSINGJOB" level="Deep" />
                <RolePrivilege name="prvWritesprk_ProcessingJobx" level="Global" />
                <RolePrivilege name="prvWritesprk_ProcessingJobRun" level="Global" />
                <RolePrivilege name="xprvWritesprk_ProcessingJob" level="Global" />
                <RolePrivilege name="prvWritesprk_Processing" level="Global" />
                <RolePrivilege name="prvWritesprk_backgroundjob" level="Global" />
                <RolePrivilege name="prvCreatesprk_backgroundjobrun" level="Global" />
                <RolePrivilege name="prvAppendTosprk_servicerequest" level="Basic" />
              </RolePrivileges>
            </Role>
            """;

        Assert.Empty(ProcessingJobGrants(role));
    }

    /// <summary>Every <c>RolePrivilege</c> naming one of the guarded privileges exactly (case-insensitive), as "name (level)".</summary>
    internal static List<string> ProcessingJobGrants(string roleXml) =>
        XDocument.Parse(roleXml)
            .Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .Where(p => GuardedPrivileges.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Select(p => $"{p.Name} ({p.Level})")
            .ToList();
}
