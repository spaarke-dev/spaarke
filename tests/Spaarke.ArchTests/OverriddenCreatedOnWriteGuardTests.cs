using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 task 082b (ontology-r1 D-203 (8c); notes/082-procedure-resolver.md "082b re-check and fix round 2"): no writer in
/// <c>src/server</c> sets <c>overriddencreatedon</c>, in particular on <c>sprk_policyversion</c> or <c>sprk_procedureassignment</c>.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> <c>ProcedureResolver</c> decides which versions of a record rule belong to a change's current episode by comparing
/// the <c>createdon</c> of the policy version with the <c>createdon</c> of the change's Exclude row (a version counts when it is created on
/// or after the row). <c>overriddencreatedon</c> is the Dataverse column that lets a writer stamp <c>createdon</c> with a chosen value
/// (data migration); a writer that set it on either table could make an older change's version look newer than the row and revive a
/// removed change. No BFF path sets it, and none may.</para>
/// <para><b>Enforced by:</b> this source scan of every <c>.cs</c> file under <c>src/server</c> (CI and the Stop hook). It is wider than the
/// two tables: ANY mention of the column name (any casing, so an early-bound <c>OverriddenCreatedOn</c> too), comments ignored, fails,
/// except the known mentions in the baseline below. Two are refusal sets, the first the create-path REFUSAL list
/// (<c>RecordColumnSets.CommonServerOwnedColumns</c>, which <c>RecordTableRules.CommonServerOwnedColumns</c> is: a caller payload that names the column is refused, never honoured; data-onboarding task 015 step 3b moved the list to <c>Spaarke.Dataverse</c>).
/// The same file's <c>MessageColumns</c> is the second refusal set (the general record writers refuse the column on a communication).
/// The others only READ the column (spaarke-rules-engine-r1 task 405h: a row whose creation date was overridden is not judged by that date); each of them is
/// the name's own constant, a read of the value or a column to select, and any other use fails. The baseline is a
/// ratchet: a new file, or one more mention in a baseline file, fails; a baseline entry that no longer has its mention fails too, so
/// the list shrinks and never goes stale. Controls: planted writes in the two real writer files fire (a quoted name, another casing, the
/// assignment table), and so does a write in a reading file; a comment, the real writer files, the refusal list and the reads do not.</para>
/// <para><b>Not covered:</b> a name built at run time (<c>"overridden" + "createdon"</c>); a <c>//</c> inside a string literal before the
/// name on the same line, which hides the rest of that line from <see cref="SourceScan.CodeText"/>; a write from outside <c>src/server</c>
/// (client TypeScript through <c>Xrm.WebApi</c>, scripts: <c>scripts/Migrate-DataverseData.ps1</c> only strips the column).</para>
/// </remarks>
public sealed class OverriddenCreatedOnWriteGuardTests
{
    private static readonly Regex ColumnName = new("overriddencreatedon", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string RefusalListFile = "src/server/shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs";

    /// <summary>
    /// The files that only read the column (task 405h). <c>EngineRowSeal.MissingSealKind</c>: an engine row with no seal is named as older than the start of
    /// sealing only by its real creation date. <c>EngineSealStart</c>: the same for the row that holds that start. <c>RenewalTaskSealCheck</c> (task 405l): selects it for
    /// <c>MissingSealKind</c>.
    /// </summary>
    private static readonly string[] ReadingFiles =
    [
        "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineRowSeal.cs",
        "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineSealStart.cs",
        "src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalTaskSealCheck.cs",
    ];

    /// <summary>Known mentions, by repo-relative path (forward slashes): file → number of mentions. Each is a refusal or a read, not a write.</summary>
    private static readonly Dictionary<string, int> Baseline = new(StringComparer.Ordinal)
    {
        [RefusalListFile] = 2, // the two refusal sets (TheBaselineMentions_AreTheRefusalSets)
        [ReadingFiles[0]] = 3, // the constant (its name and its value) and one read
        [ReadingFiles[1]] = 2, // one column to select and one read
        [ReadingFiles[2]] = 1, // one column to select
    };

    private static readonly string[] WriterFiles =
    [
        Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Finance", "RuleSetService.cs"),
        Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Finance", "Procedures", "ProcedureAssignmentService.cs"),
    ];

    /// <summary>Each mention of the column name in the code (line comments removed), as "line N".</summary>
    internal static IReadOnlyList<string> Mentions(IEnumerable<string> lines)
    {
        var code = SourceScan.CodeText(lines);
        return ColumnName.Matches(code).Select(m => $"line {SourceScan.LineOf(code, m.Index)}").ToList();
    }

    private static string Key(string file) => SourceScan.Relative(file).Replace('\\', '/');

    [Fact(DisplayName = "Task 082b (D-203 (8c)): no writer in src/server sets overriddencreatedon; every mention is the create-path refusal list or a listed read")]
    public void NoWriter_SetsOverriddenCreatedOn()
    {
        var files = SourceScan.ServerSourceFiles().ToList();
        Assert.True(files.Count > 100, $"Only {files.Count} server source files were found; the guard would be vacuous.");

        var found = files
            .Select(f => (Key: Key(f), Mentions: Mentions(SourceScan.ReadLines(f))))
            .Where(x => x.Mentions.Count > 0)
            .ToDictionary(x => x.Key, x => x.Mentions, StringComparer.Ordinal);

        var problems = new List<string>();
        foreach (var (file, mentions) in found)
        {
            var allowed = Baseline.GetValueOrDefault(file);
            if (mentions.Count > allowed)
            {
                problems.Add($"{file}: {mentions.Count} mention(s) of overriddencreatedon ({string.Join(", ", mentions)}), {allowed} allowed; "
                    + "no writer may stamp createdon (the record-rule episode boundary reads it)");
            }
        }

        foreach (var (file, allowed) in Baseline)
        {
            if (found.GetValueOrDefault(file)?.Count is not { } count || count < allowed)
            {
                problems.Add($"{file}: the baseline expects {allowed} mention(s) and finds {found.GetValueOrDefault(file)?.Count ?? 0}; remove or lower the baseline entry");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>The three shapes a read has: the constant's declaration, the value read from a row, and a query's column set.</summary>
    private static readonly Regex ReadShape = new(
        @"const string OverriddenCreatedOnColumn = ""overriddencreatedon""|\.GetAttributeValue<DateTime\?>\((EngineRowSeal\.)?OverriddenCreatedOnColumn\)|new ColumnSet\([^()]*\bEngineRowSeal\.OverriddenCreatedOnColumn\)",
        RegexOptions.CultureInvariant);

    /// <summary>The mentions that are left when the reads are taken out.</summary>
    private static int NotReads(IEnumerable<string> lines) => ColumnName.Matches(ReadShape.Replace(SourceScan.CodeText(lines), string.Empty)).Count;

    [Fact(DisplayName = "Task 082b (D-203 (8c)), 405h: each mention in a reading file is the name's constant, a read of the value or a column to select; a write there, in any shape, is not")]
    public void TheReadingFiles_OnlyRead()
    {
        foreach (var file in ReadingFiles)
        {
            var lines = SourceScan.ReadLines(Path.Combine(SourceScan.RepoRoot, file.Replace('/', Path.DirectorySeparatorChar)));
            Assert.True(NotReads(lines) == 0, $"{file} mentions overriddencreatedon other than to read it");

            foreach (var planted in new[]
                     {
                         "row[OverriddenCreatedOnColumn] = created;", "fields[EngineRowSeal.OverriddenCreatedOnColumn] = created;", "[\"overriddencreatedon\"] = created,",
                         "fields.Add(EngineRowSeal.OverriddenCreatedOnColumn, created);", "var columns = new[] { OverriddenCreatedOnColumn };",
                     })
                Assert.Equal(1, NotReads(lines.Append(planted)));
        }
    }

    [Fact(DisplayName = "Task 082b (D-203 (8c)): the baseline's refusal mentions really are the refusal sets, not writes")]
    public void TheBaselineMentions_AreTheRefusalSets()
    {
        var file = Path.Combine(SourceScan.RepoRoot, RefusalListFile.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(file), $"{file} was not found; the guard would be vacuous.");

        var statements = SourceScan.Statements(SourceScan.ReadLines(file)).Where(s => ColumnName.IsMatch(s.Statement)).ToList();

        Assert.Collection(statements,
            s => Assert.Contains("FrozenSet<string> CommonServerOwnedColumns = Of(", s.Statement, StringComparison.Ordinal),
            s => Assert.Contains("FrozenSet<string> MessageColumns = Of(", s.Statement, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "Task 082b (D-203 (8c)): the guard fires on a planted write of overriddencreatedon in a policy-version or assignment writer (must-fire control)")]
    [InlineData(0, "version[\"overriddencreatedon\"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);")]
    [InlineData(0, "[\"OverriddenCreatedOn\"] = importedAt,")]
    [InlineData(1, "new Entity(\"sprk_procedureassignment\") { [\"overriddencreatedon\"] = DateTime.UtcNow };")]
    [InlineData(1, "row.OverriddenCreatedOn = DateTime.UtcNow;")]
    public void TheGuard_FiresOnAPlantedWrite(int writer, string planted)
    {
        Assert.True(File.Exists(WriterFiles[writer]), $"{WriterFiles[writer]} was not found; the control would be vacuous.");
        var lines = SourceScan.ReadLines(WriterFiles[writer]).Append(planted);

        Assert.NotEmpty(Mentions(lines));
    }

    [Fact(DisplayName = "Task 082b (D-203 (8c)): the guard stays quiet on a comment naming the column and on the real writers (must-not-fire control)")]
    public void TheGuard_StaysQuiet_OnAComment_AndOnTheRealWriters()
    {
        Assert.Empty(Mentions(["// never set overriddencreatedon on sprk_policyversion: the episode boundary reads createdon", "/// <c>OverriddenCreatedOn</c> is refused"]));
        foreach (var writer in WriterFiles)
        {
            Assert.True(File.Exists(writer), $"{writer} was not found; the control would be vacuous.");
            Assert.Empty(Mentions(SourceScan.ReadLines(writer)));
        }
    }
}
