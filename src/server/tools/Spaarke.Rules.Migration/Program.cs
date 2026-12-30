using System.Globalization;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Reports;

namespace Spaarke.Rules.Migration;

/// <summary>
/// Entry point of the spike migration tool (task 003, steps 0 to 3 of the migration plan).
/// <code>
/// Spaarke.Rules.Migration &lt;command&gt;... [--legacy folder] [--out folder] [--drafts folder] [--expect-rules n]
///   commands: freeze (freeze-manifest.json), classify (classification.json), vocabulary (vocabulary.json),
///             all, assemble (spike steps 4 to 7: drafts under --drafts, default content/docketing/drafts/spike,
///             and assembly.json; every draft must pass the content validator), coverage (step 9: coverage.json;
///             implies assemble), regression (step 10: regression-2020-10-02.json, golden case-051 read from --golden,
///             default content/docketing/golden/date-edge-cases), migrate (task 203: every jurisdiction, drafts under
///             --full-drafts, default content/docketing/drafts, and coverage-full.json; implies coverage). counts.md is written on every run.
///             backfill-stage (task 606b: sets the rule-level stage on the migrated rules from classification.json and writes stage-backfill.json;
///             file-only, needs no legacy data; own options, see <see cref="Stage.StageBackfillCommand"/>).
/// </code>
/// Exit codes are in <see cref="ExitCodes"/>. The tool refuses any argument that names a forbidden legacy
/// file (credentials or personal data) before it touches the file system.
/// </summary>
public static class Program
{
    /// <summary>The decoded legacy tables, kept outside the repository and read in place.</summary>
    public const string DefaultLegacyFolder = @"C:\code_files\spaarke-rules-legacy-data\legacy-json\";

    /// <summary>Where the reports go, relative to the repository root.</summary>
    public static readonly string[] ReportFolderSegments = ["content", "docketing", "migration", "reports"];

    /// <summary>Where the spike drafts go, relative to the repository root.</summary>
    public static readonly string[] DraftFolderSegments = ["content", "docketing", "drafts", "spike"];

    /// <summary>Where the golden date corpus is (case-051, the regression case), relative to the repository root.</summary>
    public static readonly string[] GoldenFolderSegments = ["content", "docketing", "golden", "date-edge-cases"];

    /// <summary>Where the full migration's drafts go (task 203), relative to the repository root: a content root.</summary>
    public static readonly string[] FullDraftFolderSegments = ["content", "docketing", "drafts"];

    /// <summary>The generated subfolders of the full drafts root, emptied before a migrate run writes them (the spike folder is kept).</summary>
    public static readonly string[] FullDraftGeneratedFolders = ["catalog", "signal-map", "rules", "_deferred"];

    private const string Usage =
        "Usage: Spaarke.Rules.Migration <freeze|classify|vocabulary|all|assemble|coverage|regression|migrate>... | backfill-stage [options] [--legacy <folder>] [--out <folder>] [--drafts <folder>] [--full-drafts <folder>] [--golden <folder>] [--expect-rules <n>] [--expect-changes <conditions,outcomes,offsets>]";

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        // The guard goes first: no argument that names a forbidden file reaches any parsing or file access.
        foreach (var argument in args)
        {
            if (ForbiddenTables.IsForbidden(argument))
            {
                stderr.WriteLine(new ForbiddenTableException(ForbiddenTables.FinalSegment(argument)).Message);
                return ExitCodes.ForbiddenRefused;
            }
        }

        // Task 606b: a file-only command (no legacy data), with its own options.
        if (args.Length > 0 && args[0] == "backfill-stage")
        {
            return Stage.StageBackfillCommand.Run(args[1..], stdout, stderr);
        }

        string? legacy = null;
        string? output = null;
        string? drafts = null;
        string? golden = null;
        string? fullDrafts = null;
        RegressionReport.ChangeCounts? expectedChanges = null;
        var expectedRules = ReviewExpectations.Rules;
        bool freeze = false, classify = false, vocabulary = false, assemble = false, coverage = false, regression = false, migrate = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "freeze":
                    freeze = true;
                    break;
                case "classify":
                    classify = true;
                    break;
                case "vocabulary":
                    vocabulary = true;
                    break;
                case "all":
                    freeze = classify = vocabulary = true;
                    break;
                case "assemble":
                    assemble = true;
                    break;
                case "coverage":
                    coverage = assemble = true;
                    break;
                case "regression":
                    regression = true;
                    break;
                case "migrate":
                    migrate = coverage = assemble = true;
                    break;
                case "--full-drafts" when i + 1 < args.Length:
                    fullDrafts = args[++i];
                    break;
                case "--golden" when i + 1 < args.Length:
                    golden = args[++i];
                    break;
                case "--legacy" when i + 1 < args.Length:
                    legacy = args[++i];
                    break;
                case "--out" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--drafts" when i + 1 < args.Length:
                    drafts = args[++i];
                    break;
                case "--expect-changes" when i + 1 < args.Length:
                    var parts = args[++i].Split(',');
                    if (parts.Length != 3 || !parts.All(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                    {
                        stderr.WriteLine("--expect-changes needs three whole numbers: conditions,outcomes,offsets.");
                        return ExitCodes.Usage;
                    }

                    var counts = parts.Select(p => int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
                    expectedChanges = new RegressionReport.ChangeCounts(counts[0], counts[1], counts[2]);
                    break;
                case "--expect-rules" when i + 1 < args.Length:
                    if (!int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out expectedRules))
                    {
                        stderr.WriteLine("--expect-rules needs a whole number.");
                        return ExitCodes.Usage;
                    }

                    break;
                case "--help" or "-h":
                    stdout.WriteLine(Usage);
                    return ExitCodes.Ok;
                default:
                    stderr.WriteLine($"Unknown or incomplete argument '{args[i]}'. {Usage}");
                    return ExitCodes.Usage;
            }
        }

        if (!freeze && !classify && !vocabulary && !assemble && !regression)
        {
            stderr.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        output ??= FindDefaultReportFolder();
        drafts ??= FindDefaultReportFolder(DraftFolderSegments);
        golden ??= FindDefaultReportFolder(GoldenFolderSegments);
        fullDrafts ??= FindDefaultReportFolder(FullDraftFolderSegments);
        if (output is null || (assemble && drafts is null) || (regression && golden is null) || (migrate && fullDrafts is null))
        {
            stderr.WriteLine("No Spaarke.sln found above the current folder: pass --out <folder>.");
            return ExitCodes.Usage;
        }

        try
        {
            var result = MigrationRunner.Run(new MigrationRequest(legacy ?? DefaultLegacyFolder, expectedRules, freeze, classify, vocabulary, assemble)
            {
                Coverage = coverage,
                Regression = regression,
                GoldenFolder = golden,
                Migrate = migrate,
                RegressionCounts = expectedChanges,
            });
            foreach (var message in result.Messages)
            {
                (result.ExitCode == ExitCodes.Ok ? stdout : stderr).WriteLine(message);
            }

            foreach (var (name, content) in result.Reports)
            {
                ReportWriter.Write(output, name, content);
                stdout.WriteLine($"Wrote {name} ({ReportWriter.Bytes(content).Length:N0} bytes).");
            }

            foreach (var (name, content) in result.Drafts)
            {
                var path = Path.Combine(drafts!, name);
                ReportWriter.Write(Path.GetDirectoryName(path)!, Path.GetFileName(path), content);
                stdout.WriteLine($"Wrote draft {name} ({ReportWriter.Bytes(content).Length:N0} bytes).");
            }

            if (migrate && result.FullDrafts.Count > 0)
            {
                // The generated folders are rewritten whole, so a draft the run no longer produces does not linger.
                foreach (var folder in FullDraftGeneratedFolders)
                {
                    var generated = Path.Combine(fullDrafts!, folder);
                    if (Directory.Exists(generated))
                    {
                        Directory.Delete(generated, recursive: true);
                    }
                }

                foreach (var (name, content) in result.FullDrafts)
                {
                    var path = Path.Combine(fullDrafts!, name);
                    ReportWriter.Write(Path.GetDirectoryName(path)!, Path.GetFileName(path), content);
                }

                stdout.WriteLine($"Wrote {result.FullDrafts.Count:N0} full-migration drafts.");
            }

            if (result.ExitCode == ExitCodes.Ok)
            {
                stdout.WriteLine("Draft - not counsel-verified: legacy content is migrated-draft until a lawyer verifies it.");
            }

            return result.ExitCode;
        }
        catch (ForbiddenTableException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.ForbiddenRefused;
        }
        catch (TableNotAllowListedException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.NotAllowListed;
        }
        catch (Exception ex) when (ex is MissingTableException or DirectoryNotFoundException or FileNotFoundException or InvalidDataException or System.Text.Json.JsonException)
        {
            stderr.WriteLine($"Input problem: {ex.Message}");
            return ExitCodes.MissingInput;
        }
    }

    /// <summary>The report folder under the repository root: found by walking up from the current folder, then from the tool, to <c>Spaarke.sln</c>.</summary>
    public static string? FindDefaultReportFolder() => FindDefaultReportFolder(ReportFolderSegments);

    /// <summary>A folder under the repository root, found the same way as the report folder.</summary>
    public static string? FindDefaultReportFolder(string[] segments)
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")))
                {
                    return Path.Combine([directory.FullName, .. segments]);
                }

                directory = directory.Parent;
            }
        }

        return null;
    }
}
