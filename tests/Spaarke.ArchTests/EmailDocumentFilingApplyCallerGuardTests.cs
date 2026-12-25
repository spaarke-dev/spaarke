using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 155e review F7 (#3879): an Office email document's filing lookups are put on its typed create
/// (<c>CreateDocumentRequest.Association</c> and <c>.RelatedFiling</c>) only through the decision the save made for it
/// (task 155b-2: <c>EmailDocumentFilingMirror.CreateFiling.PlanAsync</c>, carried to the worker by task 155c).
/// <c>EmailDocumentFilingMap.TryApply(CreateDocumentRequest, …)</c> is public, so this guard lists the callers allowed to
/// apply a filing to a create; any other caller fails the build.
/// </summary>
/// <remarks>
/// <para><b>The signal.</b> A source scan of <c>src/server/**</c> for a call <c>EmailDocumentFilingMap.TryApply(</c>, line
/// comments stripped and string literals blanked, attributed to its file. Each approved file must still call it (a stale entry
/// fails, so the list cannot rot).</para>
/// <para><b>Limits.</b> A call through <c>using static</c>, a delegate or reflection is not seen. The create helper
/// (<c>EmailDocumentFilingMirror.CreateFiling</c>) writes its filing on an <c>Entity</c> create, not through this method, so it
/// is not a caller. Enforced by: ArchTests (CI and the Stop hook), root CLAUDE.md §16.</para>
/// <para><b>Controls.</b> <see cref="Detector_MustFireAndMustNotFire"/>: a synthetic caller is flagged; a comment, a string, the
/// declaration and <c>DocumentAssociationMap.TryApply</c> are not.</para>
/// </remarks>
public class EmailDocumentFilingApplyCallerGuardTests
{
    /// <summary>An approved caller: its file (repo-relative, forward slashes) and why it may apply a filing to a create.</summary>
    private sealed record Caller(string File, string Reason);

    private static readonly IReadOnlyList<Caller> ApprovedCallers = new[]
    {
        new Caller("src/server/api/Sprk.Bff.Api/Services/Office/OfficeDocumentPersistence.cs",
            "Task 155b-2: the Office save's .eml create, with the targets the save decided (EmailFilingAtCreate) from the plan. "
            + "Task 162 gate F1: a copy stored in its canonical's secure container, linked to the secure record that claims it "
            + "(server-derived, never from the request)."),
        new Caller("src/server/api/Sprk.Bff.Api/Workers/Office/UploadFinalizationWorker.cs",
            "Task 155c: the attachment children and the fallback create, with the decision the save carried on the payload."),
        new Caller("src/server/api/Sprk.Bff.Api/Services/Office/OfficeService.cs",
            "Task 155b-2: a scratch request, never sent, that proves the plan's filing can be staged before any write."),
    };

    private static readonly Regex Call = new(
        @"\bEmailDocumentFilingMap\s*\.\s*TryApply\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex StringLiteral = new(
        @"@""(?:[^""]|"""")*""|""(?:[^""\\\n]|\\.)*""", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact(DisplayName = "Task 155e F7: only the approved callers apply an email document's filing to a create")]
    public void OnlyTheApprovedCallersApplyTheFilingToACreate()
    {
        var sites = SourceScan.ServerSourceFiles()
            .SelectMany(f => CallsIn(Normalize(SourceScan.Relative(f)), File.ReadAllLines(f)))
            .ToList();

        var problems = sites
            .Where(s => !ApprovedCallers.Any(c => c.File == s.File))
            .Select(s => $"NEW caller of EmailDocumentFilingMap.TryApply: {s.File}:{s.Line}")
            .Concat(ApprovedCallers
                .Where(c => !sites.Any(s => s.File == c.File))
                .Select(c => $"STALE entry {c.File}: it no longer calls EmailDocumentFilingMap.TryApply. Remove it."))
            .ToList();

        Assert.True(problems.Count == 0,
            "An email document's filing is applied to its create only from the decision the save made (task 155b-2/155c). A new "
            + "caller takes that decision, or is reviewed and listed here with its reason:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 155e F7: control - a call is found; a comment, a string, the declaration and the other map are not")]
    public void Detector_MustFireAndMustNotFire()
    {
        const string source = """
            namespace Control;
            internal static class Synthetic
            {
                internal static void Writes(CreateDocumentRequest request, Targets targets)
                {
                    EmailDocumentFilingMap.TryApply(request, targets);
                    _ = Spaarke.Dataverse.EmailDocumentFilingMap
                        .TryApply(request, targets);
                }

                internal static void DoesNot(CreateDocumentRequest request)
                {
                    // EmailDocumentFilingMap.TryApply(request, targets);   (a comment)
                    var text = "set through EmailDocumentFilingMap.TryApply(request) (a string)";
                    DocumentAssociationMap.TryApply(request, "matter", Guid.Empty);
                }

                public static bool TryApply(CreateDocumentRequest request, Targets targets) => true;
            }
            """;

        var sites = CallsIn("src/server/control/Synthetic.cs", source.Split('\n')).ToList();

        Assert.Equal(new[] { 6, 7 }, sites.Select(s => s.Line).ToArray());
        Assert.All(sites, s => Assert.False(ApprovedCallers.Any(c => c.File == s.File), "a synthetic caller is never approved"));
    }

    [Fact(DisplayName = "Task 155e F7: control - every approved caller is seen calling it (the scan has its signal)")]
    public void EveryApprovedCallerIsSeen()
    {
        foreach (var caller in ApprovedCallers)
        {
            var path = Path.Combine(SourceScan.RepoRoot, caller.File.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"{caller.File} not found; update this guard if the file moved.");
            Assert.NotEmpty(CallsIn(caller.File, File.ReadAllLines(path)));
        }
    }

    private static IEnumerable<(string File, int Line)> CallsIn(string file, IReadOnlyList<string> lines)
    {
        var code = SourceScan.CodeText(lines.Select(l => StringLiteral.Replace(l, "\"\"")));
        foreach (Match match in Call.Matches(code))
            yield return (file, SourceScan.LineOf(code, match.Index));
    }

    private static string Normalize(string relative) => relative.Replace('\\', '/');
}
