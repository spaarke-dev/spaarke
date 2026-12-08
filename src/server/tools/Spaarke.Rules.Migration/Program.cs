using System.Globalization;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Reports;

namespace Spaarke.Rules.Migration;

/// <summary>
/// Entry point of the spike migration tool (task 003, steps 0 to 3 of the migration plan).
/// <code>
/// Spaarke.Rules.Migration &lt;command&gt;... [--legacy folder] [--out folder] [--expect-rules n]
///   commands: freeze (freeze-manifest.json), classify (classification.json), vocabulary (vocabulary.json),
///             all. counts.md is written on every run.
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

    private const string Usage =
        "Usage: Spaarke.Rules.Migration <freeze|classify|vocabulary|all>... [--legacy <folder>] [--out <folder>] [--expect-rules <n>]";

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

        string? legacy = null;
        string? output = null;
        var expectedRules = ReviewExpectations.Rules;
        bool freeze = false, classify = false, vocabulary = false;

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
                case "--legacy" when i + 1 < args.Length:
                    legacy = args[++i];
                    break;
                case "--out" when i + 1 < args.Length:
                    output = args[++i];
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

        if (!freeze && !classify && !vocabulary)
        {
            stderr.WriteLine(Usage);
            return ExitCodes.Usage;
        }

        output ??= FindDefaultReportFolder();
        if (output is null)
        {
            stderr.WriteLine("No Spaarke.sln found above the current folder: pass --out <folder>.");
            return ExitCodes.Usage;
        }

        try
        {
            var result = MigrationRunner.Run(new MigrationRequest(legacy ?? DefaultLegacyFolder, expectedRules, freeze, classify, vocabulary));
            foreach (var message in result.Messages)
            {
                (result.ExitCode == ExitCodes.Ok ? stdout : stderr).WriteLine(message);
            }

            foreach (var (name, content) in result.Reports)
            {
                ReportWriter.Write(output, name, content);
                stdout.WriteLine($"Wrote {name} ({ReportWriter.Bytes(content).Length:N0} bytes).");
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
        catch (Exception ex) when (ex is MissingTableException or DirectoryNotFoundException or InvalidDataException or System.Text.Json.JsonException)
        {
            stderr.WriteLine($"Input problem: {ex.Message}");
            return ExitCodes.MissingInput;
        }
    }

    /// <summary>The report folder under the repository root: found by walking up from the current folder, then from the tool, to <c>Spaarke.sln</c>.</summary>
    public static string? FindDefaultReportFolder()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")))
                {
                    return Path.Combine([directory.FullName, .. ReportFolderSegments]);
                }

                directory = directory.Parent;
            }
        }

        return null;
    }
}
