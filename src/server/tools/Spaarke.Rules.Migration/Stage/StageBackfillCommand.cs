using Spaarke.Rules.Migration.Reports;

namespace Spaarke.Rules.Migration.Stage;

/// <summary>
/// <c>Spaarke.Rules.Migration backfill-stage [--content folder] [--classification file] [--root folder]... [--report folder] [--check]</c> (task 606b).
/// Sets the rule-level <c>stage</c> on the migrated rules from <c>classification.json</c> (see <see cref="StageBackfill"/>) and writes
/// <see cref="StageBackfill.ReportFile"/> to the reports folder. Needs no legacy data. <c>--check</c> writes nothing and exits
/// <see cref="ExitCodes.SelfCheckFailed"/> when any rule file or the report would change (the idempotency and staleness check).
/// </summary>
public static class StageBackfillCommand
{
    /// <summary>The rule folders under the content folder: the machine drafts and the curated rules (both carry <c>migratedFrom</c>).</summary>
    public static readonly string[] DefaultRoots = ["drafts/rules", "rules"];

    private const string Usage =
        "Usage: Spaarke.Rules.Migration backfill-stage [--content <folder>] [--classification <file>] [--root <folder under content>]... [--report <folder>] [--check]";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? content = null, classification = null, report = null;
        var roots = new List<string>();
        var check = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--content" when i + 1 < args.Length:
                    content = args[++i];
                    break;
                case "--classification" when i + 1 < args.Length:
                    classification = args[++i];
                    break;
                case "--root" when i + 1 < args.Length:
                    roots.Add(args[++i]);
                    break;
                case "--report" when i + 1 < args.Length:
                    report = args[++i];
                    break;
                case "--check":
                    check = true;
                    break;
                case "--help" or "-h":
                    stdout.WriteLine(Usage);
                    return ExitCodes.Ok;
                default:
                    stderr.WriteLine($"Unknown or incomplete argument '{args[i]}'. {Usage}");
                    return ExitCodes.Usage;
            }
        }

        content ??= Program.FindDefaultReportFolder(["content", "docketing"]);
        if (content is null)
        {
            stderr.WriteLine("No Spaarke.sln found above the current folder: pass --content <folder>.");
            return ExitCodes.Usage;
        }

        report ??= Path.Combine(content, "migration", "reports");
        classification ??= Path.Combine(report, "classification.json");
        if (roots.Count == 0)
        {
            roots.AddRange(DefaultRoots);
        }

        try
        {
            var stageById = StageBackfill.ReadClassification(File.ReadAllText(classification));
            var result = StageBackfill.Run(content, roots, stageById, write: !check);
            var text = StageBackfill.Report(result, roots);
            var reportPath = Path.Combine(report, StageBackfill.ReportFile);
            var reportChanged = !File.Exists(reportPath) || !ReportWriter.Bytes(text).AsSpan().SequenceEqual(File.ReadAllBytes(reportPath));

            stdout.WriteLine($"Rules read: {result.Entries.Count:N0}. Stage set: {result.Set:N0}. Conflict (left unset): {result.Conflict:N0}. None (left unset): {result.None:N0}.");
            stdout.WriteLine($"Rule files {(check ? "that would change" : "changed")}: {result.Changed:N0}.");
            if (check)
            {
                if (result.Changed > 0 || reportChanged)
                {
                    stderr.WriteLine($"STALE: {result.Changed:N0} rule file(s) and {(reportChanged ? "the report" : "no report")} would change; run backfill-stage.");
                    return ExitCodes.SelfCheckFailed;
                }

                return ExitCodes.Ok;
            }

            if (reportChanged)
            {
                ReportWriter.Write(report, StageBackfill.ReportFile, text);
            }

            stdout.WriteLine($"Wrote {StageBackfill.ReportFile} ({ReportWriter.Bytes(text).Length:N0} bytes).");
            stdout.WriteLine("Draft - not counsel-verified: the stage is browsing metadata and is not read by evaluation.");
            return ExitCodes.Ok;
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException or InvalidDataException or System.Text.Json.JsonException)
        {
            stderr.WriteLine($"Input problem: {ex.Message}");
            return ExitCodes.MissingInput;
        }
    }
}
