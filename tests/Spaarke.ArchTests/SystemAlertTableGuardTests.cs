using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// admin-monitoring-list-r1 FR-19 (ADR-038 Amendment A1): the table <c>sprk_systemalert</c> is INFORMATION ONLY. Administrators may edit its
/// rows, so nothing in the product decides anything from them. This guard fails when a source file outside the alert service names the table.
/// </summary>
/// <remarks>
/// <para><b>What is scanned.</b> Every <c>.cs</c>, <c>.ts</c>, <c>.tsx</c> and <c>.js</c> file under <c>src/</c>, except build output and installed
/// packages (<see cref="SkippedFolders"/>). Upper and lower case are the same, and a comment counts too. The unpacked solution source is
/// XML and is not scanned: it declares the table, the roles and the form.</para>
/// <para><b>When this guard fails.</b> Do not read the table. Take what you need from its origin: the run history of a job, a queue's own
/// count, or the record itself. To report a problem, call <c>SystemAlertService</c>, which needs no table name. If a comment is the cause,
/// say "the System alerts list". A new entry in <see cref="AllowedPaths"/> needs the approval of the owner of FR-19, a written reason and an
/// ADR; the entry must show that nothing is decided from a row.</para>
/// <para><b>Limits.</b> A name match: a table name put together from parts at run time is not seen, and neither is a file of another
/// type.</para>
/// </remarks>
public class SystemAlertTableGuardTests
{
    private const string Table = "sprk_systemalert";

    /// <summary>The folders that may name the table, each with its reason.</summary>
    private static readonly (string Path, string Reason)[] AllowedPaths =
    [
        ("src/server/api/Sprk.Bff.Api/Services/SystemAlerts/",
            "The service that writes the rows. It reads a row only to update that same row (FR-02 to FR-05), and the open "
            + "rows of single held e-mails only to decide which of these same rows to write (FR-27), in the BFF under ADR-052."),
    ];

    private static readonly string[] Extensions = [".cs", ".ts", ".tsx", ".js"];

    /// <summary>Build output and installed packages.</summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "dist", "out", "build" };

    [Fact(DisplayName = "FR-19: no source file outside the alert service names sprk_systemalert")]
    public void TheAlertTable_IsNamedOnlyByItsService()
    {
        var files = SourceFiles(Path.Combine(SourceScan.RepoRoot, "src")).Select(f => (Path: Relative(f), File: f)).ToList();

        // Not a scan of nothing: each kind of file is there, and the service itself is among them and is seen to name the table.
        Assert.All(Extensions, extension => Assert.Contains(files, f => f.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)));
        Assert.All(AllowedPaths, allowed => Assert.Contains(files, f =>
            f.Path.StartsWith(allowed.Path, StringComparison.Ordinal) && NamesTheTable(SourceScan.ReadText(f.File))));

        var problems = files.AsParallel().Where(f => IsViolation(f.Path, SourceScan.ReadText(f.File))).Select(f => f.Path).Order().ToList();
        Assert.True(problems.Count == 0,
            "The System alerts list is information only (admin-monitoring-list-r1 FR-19): nothing reads it to decide something. See \"When this "
            + "guard fails\" in SystemAlertTableGuardTests:\n  " + string.Join("\n  ", problems));
    }

    [Theory(DisplayName = "FR-19 guard (must fire): a file outside the service that names the table, in any letter case")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Jobs/Sample.cs", "var query = new QueryExpression(\"sprk_systemalert\");")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Jobs/Sample.cs", "var privilege = \"prvReadSPRK_SystemAlert\";")]
    [InlineData("src/client/shared/Sample.ts", "await webApi.retrieveMultipleRecords('sprk_SystemAlert');")]
    [InlineData("src/solutions/Sample/src/App.tsx", "const url = `/api/data/v9.2/sprk_systemalerts`;")]
    [InlineData("src/client/webresources/js/sprk_sample.js", "Xrm.WebApi.retrieveMultipleRecords(\"sprk_systemalert\");")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/SystemAlertsReport/Sample.cs", "const string Table = \"sprk_systemalert\";")]
    public void AFileOutsideTheService_Fires(string path, string source) => Assert.True(IsViolation(path, source));

    [Theory(DisplayName = "FR-19 guard (must not fire): the service itself, and a caller of the service")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/SystemAlerts/Sample.cs", "public const string EntityLogicalName = \"sprk_systemalert\";")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Jobs/Sample.cs", "await _alerts.RaiseAsync(SystemAlertCode.JobsFailed, subject, ct: ct);")]
    public void TheServiceAndItsCallers_DoNotFire(string path, string source) => Assert.False(IsViolation(path, source));

    private static bool IsViolation(string path, string source) =>
        NamesTheTable(source) && !AllowedPaths.Any(allowed => path.StartsWith(allowed.Path, StringComparison.Ordinal));

    private static bool NamesTheTable(string source) => source.Contains(Table, StringComparison.OrdinalIgnoreCase);

    private static string Relative(string file) => Path.GetRelativePath(SourceScan.RepoRoot, file).Replace('\\', '/');

    /// <summary>The source files below <paramref name="folder"/>. Skipped folders are not entered, and neither are links to other folders.</summary>
    private static IEnumerable<string> SourceFiles(string folder) =>
        Directory.EnumerateFiles(folder).Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Concat(new DirectoryInfo(folder).EnumerateDirectories()
                .Where(d => !SkippedFolders.Contains(d.Name) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .SelectMany(d => SourceFiles(d.FullName)));
}
